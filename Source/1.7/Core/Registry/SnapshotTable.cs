using System;
using System.Runtime.CompilerServices;
using System.Threading;

namespace OverHaulers
{
    /// <summary>
    /// [CACHE-03] CONCURRENT MASS SNAPSHOT TABLE
    /// Instance implementation of the atomic registry mapping pawn IDs to mass capacity offsets, baseline guards and optional final capacities.
    /// Operates as a dynamic power-of-two open-addressing table, initialized at <see cref="DefaultCapacity"/> slots and able to contract to its
    /// configured minimum or grow as needed while storing aligned 32-bit float offsets. Implements Backward-Shift Deletion (Algorithm R) synchronized via a lock-free
    /// Sequence Counter (SeqLock) and Read-Copy-Update (RCU) atomic compound buffer snapshotting.
    /// Validated reads return a coherent snapshot without allocation; contention timeouts return a neutral miss.
    /// Resides under Source/Core/Registry/.
    /// </summary>
    /// <remarks>
    /// ARCHITECTURAL DESIGN RATIONALE (ZERO-LOCK ATOMIC CONCURRENCY &amp; DYNAMIC SIZING):
    /// 1. Dynamic Sizing: Starts at <see cref="DefaultCapacity"/> slots and scales between the configured minimum
    ///    and <see cref="MaxCapacity"/> based on load factor watermarks.
    /// 2. Linear Probing: The probe window is bounded to 16 consecutive slots in the parallel arrays.
    /// 3. RCU Compound Buffer Capture: Parallel arrays and their bitwise mask are encapsulated within an immutable TableBuffer instance.
    ///    Readers snapshot this compound reference via an atomic Volatile.Read, mathematically preventing length mismatches,
    ///    uninitialized element reads, and IndexOutOfRangeException during concurrent resizes on weak-memory architectures (ARM64).
    /// 4. Direct 32-Bit Float Reads: Reads and writes to aligned 32-bit floats are hardware-atomic on x86 and ARM.
    /// 5. Backward-Shift Deletion (Algorithm R) &amp; SeqLock: Traditional open-addressing uses "tombstones" which degrade search performance.
    ///    Backward-shift deletion physically slides displaced cluster keys backward to fill the vacuum, keeping probe chains compact.
    /// 6. Upper-Bit Folded Multiplicative Hashing: Cascaded 9-bit XOR folding (<c>h ^= h >> 9; h ^= h >> 18</c>) followed by Knuth
    ///    multiplication (<c>&amp; mask</c>) preserves Weyl dispersion, disperses power-of-two strides, and splits buckets into orthogonal
    ///    halves (<c>b</c> and <c>b + C</c>) on resize.
    /// 7. Zero-Contention Telemetry: Reader conflict retries, probe step depths, and slot displacements are tracked via gated atomic accumulators.
    ///
    /// Threading contract: <see cref="WriteState"/>, <see cref="Evict"/>, <see cref="BeginEvictionBatch"/>,
    /// <see cref="EndEvictionBatch"/> and <see cref="Reset"/> must only be called from one thread at a time
    /// (the main thread in the live instance); read methods may be called concurrently from any thread.
    /// </remarks>
    public sealed class SnapshotTable
    {
        #region 1. CONSTANTS & NESTED DATA MODELS

        /// <summary>Default initial slot count of the live table, accommodating active simultaneous map populations.</summary>
        public const int DefaultCapacity = 512;

        /// <summary>Minimum power-of-two slot count permitted for dynamic tables.</summary>
        public const int MinCapacity = 64;

        /// <summary>Maximum power-of-two slot count permitted for dynamic tables.</summary>
        public const int MaxCapacity = 8192;

        /// <summary>Maximum linear probe depth before replacing the root hash bucket.</summary>
        public const int MaxProbeSteps = 16;

        /// <summary>Maximum reader retry attempts when encountering a concurrent writer mutation.</summary>
        private const int MaxReaderRetries = 8;

        private const int BaselineBlockedFlag = 1;
        private const int FinalCapacityFlag = 2;

        /// <summary>Knuth's 32-bit golden ratio multiplicative hash constant.</summary>
        private const uint HashMultiplier = 2654435761u;

        /// <summary>Load factor threshold triggering power-of-two expansion (65% occupancy).</summary>
        internal const float HighWatermarkRatio = 0.65f;

        /// <summary>Load factor threshold triggering power-of-two contraction with wide hysteresis (25% occupancy).</summary>
        internal const float LowWatermarkRatio = 0.25f;

        /// <summary>
        /// [CACHE-03] Immutable compound array buffer holding parallel pawn ID and capacity snapshot arrays.
        /// Enables atomic single-pointer publication (RCU) across dynamic table resizes, guaranteeing
        /// identical array lengths and eliminating torn-reference race conditions.
        /// </summary>
        private sealed class TableBuffer
        {
            public readonly int Capacity;
            public readonly uint Mask;
            public readonly int[] PawnIds;
            public readonly float[] Offsets;
            public readonly int[] StateFlags;
            public readonly float[] FinalCapacities;

            public TableBuffer(int capacity)
            {
                this.Capacity = capacity;
                this.Mask = (uint)(capacity - 1);
                this.PawnIds = new int[capacity];
                this.Offsets = new float[capacity];
                this.StateFlags = new int[capacity];
                this.FinalCapacities = new float[capacity];
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public void Clear()
            {
                Array.Clear(this.PawnIds, 0, this.Capacity);
                Array.Clear(this.Offsets, 0, this.Capacity);
                Array.Clear(this.StateFlags, 0, this.Capacity);
                Array.Clear(this.FinalCapacities, 0, this.Capacity);
            }
        }

        /// <summary>
        /// Stack-only log payload populated inside a SeqLock mutation window and emitted strictly
        /// after the even version is restored, preventing console I/O from stalling background readers.
        /// </summary>
        private struct MutationLogEvent
        {
            public bool HasResize;
            public int OldCapacity;
            public int NewCapacity;
            public int Occupied;
            public float LoadPercent;

            public bool HasClear;
            public int ClearedCount;
            public int RestoredCapacity;

            public string WarningKey;
            public string WarningMessage;
        }

        #endregion

        #region 2. INSTANCE FIELDS & BACKING STATE

        private readonly int minConfiguredCapacity;
        private readonly bool forwardTelemetry;

        // Compound array buffer reassigned atomically via Volatile.Write during resize
        private TableBuffer activeBuffer;

        // Sequence counter for optimistic concurrency: Even = stable; Odd = writer mutation in flight.
        private int tableVersion;

        // Active non-zero slot counter tracking resident entries.
        private int occupiedSlots;

        // Main-thread eviction batch state; contractions are applied once when the outermost batch ends.
        private int evictionBatchDepth;
        private bool contractionPending;

        // High-water diagnostic throttle and blocked-expansion state
        private bool hasLoggedHighWaterWarning;
        private bool expansionBlocked;

        // Instance-local diagnostics, independent of the global PerformanceTelemetry.
        private long readerRetries;
        private long readerTimeouts;
        private long displacedWrites;

        #endregion

        #region 3. PROPERTIES & ENCAPSULATED ACCESSORS

        /// <summary>Slot count of this table.</summary>
        public int Capacity => Volatile.Read(ref activeBuffer).Capacity;

        /// <summary>Retrieves the exact count of occupied, non-zero slots currently residing in the atomic table.</summary>
        public int OccupiedSlotsCount => Volatile.Read(ref occupiedSlots);

        /// <summary>Current load factor percentage in the range 0 to 100.</summary>
        public float OccupancyPercentage
        {
            get
            {
                int cap = Volatile.Read(ref activeBuffer).Capacity;
                return cap > 0 ? ((float)OccupiedSlotsCount / cap) * 100f : 0f;
            }
        }

        /// <summary>Number of reader retries caused by concurrent writer mutations since creation or the last <see cref="ResetCounters"/>.</summary>
        public long ReaderRetries => Interlocked.Read(ref readerRetries);

        /// <summary>Number of reads that exhausted every retry and fell back to the neutral default.</summary>
        public long ReaderTimeouts => Interlocked.Read(ref readerTimeouts);

        /// <summary>Number of writes that found the probe window saturated and displaced the root occupant.</summary>
        public long DisplacedWrites => Interlocked.Read(ref displacedWrites);

        #endregion

        #region 4. LIFECYCLE & RESET METHODS

        /// <summary>
        /// Creates a new atomic snapshot table.
        /// </summary>
        /// <param name="capacity">Initial slot count; must be a power of two, at least twice <see cref="MaxProbeSteps"/>, and no greater than <see cref="MaxCapacity"/>.</param>
        /// <param name="forwardTelemetry">When true, hit/miss/retry/probe events are reported to <see cref="PerformanceTelemetry"/>.</param>
        /// <param name="minimumCapacity">Smallest capacity available to contraction and reset; defaults to <see cref="MinCapacity"/>.</param>
        public SnapshotTable(int capacity = DefaultCapacity, bool forwardTelemetry = false, int minimumCapacity = MinCapacity)
        {
            if (capacity < MaxProbeSteps * 2 || (capacity & (capacity - 1)) != 0)
            {
                throw new ArgumentException("Capacity must be a power of two and at least " + (MaxProbeSteps * 2) + ".", nameof(capacity));
            }
            if (capacity > MaxCapacity)
            {
                throw new ArgumentOutOfRangeException(nameof(capacity), "Capacity cannot exceed " + MaxCapacity + ".");
            }
            if (minimumCapacity < MaxProbeSteps * 2 || (minimumCapacity & (minimumCapacity - 1)) != 0 || minimumCapacity > capacity)
            {
                throw new ArgumentException("Minimum capacity must be a power of two, at least " + (MaxProbeSteps * 2) + ", and no greater than the initial capacity.", nameof(minimumCapacity));
            }

            this.minConfiguredCapacity = minimumCapacity;
            this.forwardTelemetry = forwardTelemetry;
            this.activeBuffer = new TableBuffer(capacity);
        }

        /// <summary>
        /// [CACHE-03] Completely flushes the atomic snapshot table on save load or world reset.
        /// Resets active occupied slot metrics to baseline zero and contracts back to the configured minimum capacity.
        /// </summary>
        public void Reset()
        {
            MutationLogEvent logEvent = default(MutationLogEvent);

            // BREAKPOINT ANCHOR: Snapshot Registry Flush
            Interlocked.Increment(ref tableVersion);

            try
            {
                int clearedEntries = occupiedSlots;
                TableBuffer current = Volatile.Read(ref this.activeBuffer);

                if (current.Capacity > minConfiguredCapacity)
                {
                    Volatile.Write(ref this.activeBuffer, new TableBuffer(minConfiguredCapacity));
                }
                else
                {
                    current.Clear();
                }

                occupiedSlots = 0;
                hasLoggedHighWaterWarning = false;
                expansionBlocked = false;
                contractionPending = false;

                if (forwardTelemetry && clearedEntries > 0)
                {
                    logEvent.HasClear = true;
                    logEvent.ClearedCount = clearedEntries;
                    logEvent.RestoredCapacity = Volatile.Read(ref this.activeBuffer).Capacity;
                }
            }
            finally
            {
                Interlocked.Increment(ref tableVersion);
            }

            EmitMutationLog(in logEvent);
        }

        /// <summary>
        /// Zeroes the instance-local retry, timeout and displacement counters.
        /// </summary>
        public void ResetCounters()
        {
            Interlocked.Exchange(ref readerRetries, 0);
            Interlocked.Exchange(ref readerTimeouts, 0);
            Interlocked.Exchange(ref displacedWrites, 0);
        }

        #endregion

        #region 5. PUBLIC CANONICAL MUTATION & READ API

        /// <summary>
        /// [CACHE-03] Writes or updates calculated Caravan Mass Capacity physical offset (kg) into the atomic table.
        /// Synchronized via SeqLock mutation boundary. Handles dynamic power-of-two growth if high watermark is crossed.
        /// </summary>
        /// <param name="pawnId">The target pawn's unique ID.</param>
        /// <param name="offset">The solved caravan mass capacity offset in kg.</param>
        public void WriteState(int pawnId, float offset) => WriteStateWithBaselineGuard(pawnId, offset, false);

        /// <summary>Writes an offset and its baseline guard as one snapshot.</summary>
        public void WriteStateWithBaselineGuard(int pawnId, float offset, bool baselineBlocked) =>
            WriteSnapshot(pawnId, offset, baselineBlocked, 0f, false);

        /// <summary>Writes an offset, baseline guard and final capacity as one snapshot.</summary>
        public void WriteCompleteState(int pawnId, float offset, bool baselineBlocked, float finalCapacity) =>
            WriteSnapshot(pawnId, offset, baselineBlocked, finalCapacity, true);

        private void WriteSnapshot(int pawnId, float offset, bool baselineBlocked, float finalCapacity, bool hasFinalCapacity)
        {
            if (pawnId <= 0) return;

            MutationLogEvent logEvent = default(MutationLogEvent);

            // BREAKPOINT ANCHOR: SeqLock Mutation Window
            Interlocked.Increment(ref tableVersion);

            try
            {
                TableBuffer buffer = Volatile.Read(ref this.activeBuffer);

                if (!expansionBlocked && buffer.Capacity < MaxCapacity
                    && (occupiedSlots + 1) >= (int)(buffer.Capacity * HighWatermarkRatio))
                {
                    ResizeInternal(buffer.Capacity << 1, ref logEvent);
                    buffer = Volatile.Read(ref this.activeBuffer);
                }

                int[] ids = buffer.PawnIds;
                float[] offsets = buffer.Offsets;
                int[] stateFlags = buffer.StateFlags;
                float[] finalCapacities = buffer.FinalCapacities;
                uint mask = buffer.Mask;

                uint baseSlot = ComputeBucketIndex(pawnId, mask);
                int targetSlot = -1;
                int probeStepsTaken = 0;
                bool isNewInsertion = false;

                for (uint i = 0; i < MaxProbeSteps; i++)
                {
                    uint slot = (baseSlot + i) & mask;
                    int candidateId = ids[slot];

                    if (candidateId == pawnId)
                    {
                        targetSlot = (int)slot;
                        probeStepsTaken = (int)(i + 1);
                        break;
                    }

                    if (candidateId == 0)
                    {
                        targetSlot = (int)slot;
                        probeStepsTaken = (int)(i + 1);
                        isNewInsertion = true;
                        break;
                    }
                }

                if (targetSlot == -1)
                {
                    // BREAKPOINT ANCHOR: Saturated Probe Displacement Fallback
                    targetSlot = (int)baseSlot;
                    probeStepsTaken = MaxProbeSteps;

                    if (ids[targetSlot] == 0)
                    {
                        isNewInsertion = true;
                    }

                    Interlocked.Increment(ref displacedWrites);
                    if (forwardTelemetry) PerformanceTelemetry.RecordWriteProbe(MaxProbeSteps, displaced: true);
                }
                else if (forwardTelemetry)
                {
                    PerformanceTelemetry.RecordWriteProbe(probeStepsTaken, displaced: false);
                }

                if (isNewInsertion)
                {
                    occupiedSlots++;
                }

                offsets[targetSlot] = offset;
                stateFlags[targetSlot] = (baselineBlocked ? BaselineBlockedFlag : 0) | (hasFinalCapacity ? FinalCapacityFlag : 0);
                finalCapacities[targetSlot] = finalCapacity;
                Volatile.Write(ref ids[targetSlot], pawnId);

                CheckHighWaterDiagnostics(ref logEvent);
            }
            finally
            {
                Interlocked.Increment(ref tableVersion);
            }

            EmitMutationLog(in logEvent);
        }

        /// <summary>
        /// Begins a main-thread eviction batch. Capacity contractions are deferred until the outermost batch ends.
        /// </summary>
        public void BeginEvictionBatch()
        {
            if (evictionBatchDepth == 0)
            {
                contractionPending = false;
            }

            evictionBatchDepth++;
        }

        /// <summary>
        /// Ends a main-thread eviction batch and publishes at most one contraction supported by the remaining entries.
        /// </summary>
        public void EndEvictionBatch()
        {
            if (evictionBatchDepth <= 0)
            {
                throw new InvalidOperationException("No SnapshotTable eviction batch is active.");
            }

            evictionBatchDepth--;
            if (evictionBatchDepth != 0) return;

            bool shouldContract = contractionPending;
            contractionPending = false;
            if (!shouldContract) return;

            MutationLogEvent logEvent = default(MutationLogEvent);

            // BREAKPOINT ANCHOR: SeqLock Mutation Window
            Interlocked.Increment(ref tableVersion);

            try
            {
                ContractToLoadTarget(ref logEvent);
            }
            finally
            {
                Interlocked.Increment(ref tableVersion);
            }

            EmitMutationLog(in logEvent);
        }

        /// <summary>
        /// [CACHE-03] Explicitly evicts a pawn entry using Backward-Shift Deletion (Algorithm R).
        /// Contracts immediately outside an eviction batch, or defers contraction until the batch completes.
        /// </summary>
        /// <param name="pawnId">The target pawn's unique ID.</param>
        /// <returns>True if a matching slot was found and cleanly evicted.</returns>
        public bool Evict(int pawnId)
        {
            if (pawnId <= 0) return false;

            MutationLogEvent logEvent = default(MutationLogEvent);
            bool evicted;

            // BREAKPOINT ANCHOR: SeqLock Mutation Window
            Interlocked.Increment(ref tableVersion);

            try
            {
                evicted = EvictInternal(pawnId);
                if (evicted)
                {
                    expansionBlocked = false;
                }

                TableBuffer buffer = Volatile.Read(ref this.activeBuffer);

                if (evicted && buffer.Capacity > minConfiguredCapacity
                    && occupiedSlots <= (int)(buffer.Capacity * LowWatermarkRatio))
                {
                    if (evictionBatchDepth > 0)
                    {
                        contractionPending = true;
                    }
                    else
                    {
                        ContractToLoadTarget(ref logEvent);
                    }
                }
            }
            finally
            {
                Interlocked.Increment(ref tableVersion);
            }

            EmitMutationLog(in logEvent);
            return evicted;
        }

        /// <summary>
        /// [CACHE-03] Reads the physical capacity offset and baseline guard under an optimistic SeqLock window.
        /// </summary>
        /// <param name="pawnId">The target pawn's unique ID; must be positive.</param>
        /// <param name="offset">The physical capacity offset in kg when found; 0 otherwise.</param>
        /// <param name="baselineBlocked">Whether the last evaluated baseline was nonpositive.</param>
        /// <returns>True if the pawn was found in a validated, untorn read; false on a miss or a contention timeout.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryReadState(int pawnId, out float offset, out bool baselineBlocked)
        {
            return TryReadSnapshot(pawnId, out offset, out baselineBlocked, out _, out _);
        }

        /// <summary>Reads all snapshot fields together, including whether a final capacity was published.</summary>
        public bool TryReadCompleteState(int pawnId, out float offset, out bool baselineBlocked, out float finalCapacity, out bool hasFinalCapacity)
        {
            return TryReadSnapshot(pawnId, out offset, out baselineBlocked, out finalCapacity, out hasFinalCapacity);
        }

        /// <summary>Reads a published final capacity; false if absent or the read times out.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool TryReadFinalCapacity(int pawnId, out float finalCapacity)
        {
            return TryReadCompleteState(pawnId, out _, out _, out finalCapacity, out bool hasFinalCapacity) && hasFinalCapacity;
        }

        private bool TryReadSnapshot(int pawnId, out float offset, out bool baselineBlocked, out float finalCapacity, out bool hasFinalCapacity)
        {
            if (pawnId <= 0)
            {
                offset = 0f;
                baselineBlocked = false;
                finalCapacity = 0f;
                hasFinalCapacity = false;
                return false;
            }

            for (int retry = 0; retry < MaxReaderRetries; retry++)
            {
                // BREAKPOINT ANCHOR: Reader Contention Retry Tracking
                if (retry > 0)
                {
                    Interlocked.Increment(ref readerRetries);
                    if (forwardTelemetry) PerformanceTelemetry.IncrementReaderRetry();
                    BackOffBeforeRetry(retry);
                }

                int v1 = Volatile.Read(ref tableVersion);
                if ((v1 & 1) != 0)
                {
                    continue;
                }

                // RCU Compound Buffer Capture: single atomic pointer load guarantees identical array generation and length
                TableBuffer buffer = Volatile.Read(ref this.activeBuffer);
                int[] ids = buffer.PawnIds;
                float[] offsets = buffer.Offsets;
                int[] stateFlags = buffer.StateFlags;
                float[] finalCapacities = buffer.FinalCapacities;
                uint localMask = buffer.Mask;

                uint baseSlot = ComputeBucketIndex(pawnId, localMask);
                float candidateOffset = 0f;
                bool candidateBaselineBlocked = false;
                float candidateFinalCapacity = 0f;
                bool candidateHasFinalCapacity = false;
                bool found = false;

                // BREAKPOINT ANCHOR: Bounded Linear Probe Search (Max 16 Steps)
                for (uint i = 0; i < MaxProbeSteps; i++)
                {
                    uint slot = (baseSlot + i) & localMask;
                    int candidateId = Volatile.Read(ref ids[slot]);

                    if (candidateId == pawnId)
                    {
                        candidateOffset = Volatile.Read(ref offsets[slot]);
                        int flags = Volatile.Read(ref stateFlags[slot]);
                        candidateBaselineBlocked = (flags & BaselineBlockedFlag) != 0;
                        candidateFinalCapacity = Volatile.Read(ref finalCapacities[slot]);
                        candidateHasFinalCapacity = (flags & FinalCapacityFlag) != 0;
                        found = true;
                        break;
                    }

                    if (candidateId == 0) break;
                }

                // BREAKPOINT ANCHOR: SeqLock Optimistic Read Validation
                // Full barrier prevents weak-memory CPUs (ARM64) from hoisting v2 ahead of the probe-loop payload loads.
                Thread.MemoryBarrier();
                int v2 = Volatile.Read(ref tableVersion);
                if (v1 == v2)
                {
                    if (found)
                    {
                        if (forwardTelemetry) PerformanceTelemetry.IncrementBackgroundHit();
                        offset = candidateOffset;
                        baselineBlocked = candidateBaselineBlocked;
                        finalCapacity = candidateFinalCapacity;
                        hasFinalCapacity = candidateHasFinalCapacity;
                        return true;
                    }

                    if (forwardTelemetry) PerformanceTelemetry.IncrementBackgroundMiss();
                    offset = 0f;
                    baselineBlocked = false;
                    finalCapacity = 0f;
                    hasFinalCapacity = false;
                    return false;
                }
            }

            // BREAKPOINT ANCHOR: Reader Contention Timeout Fallback
            Interlocked.Increment(ref readerTimeouts);
            if (forwardTelemetry)
            {
                PerformanceTelemetry.IncrementReaderTimeout();
                PerformanceTelemetry.IncrementBackgroundMiss();
            }

            offset = 0f;
            baselineBlocked = false;
            finalCapacity = 0f;
            hasFinalCapacity = false;
            return false;
        }

        #endregion

        #region 6. SECONDARY ENTRY POINTS & DIAGNOSTIC SLOTS

        /// <summary>Attempts to read the cached offset, ignoring baseline status.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryReadOffset(int pawnId, out float offset)
        {
            return TryReadState(pawnId, out offset, out _);
        }

        /// <summary>
        /// [CACHE-03] Safely retrieves the cached Caravan Mass Capacity offset (kg) from any thread.
        /// Lock-free and zero-allocation, with a neutral fallback on miss or contention timeout.
        /// Thin pass-through to <see cref="TryReadOffset"/>.
        /// </summary>
        /// <param name="pawnId">The target pawn's unique ID.</param>
        /// <returns>The physical offset in kg (defaults to 0.0f if not cached).</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float GetOffsetThreadSafe(int pawnId)
        {
            if (pawnId <= 0) return 0f;
            return TryReadOffset(pawnId, out float offset) ? offset : 0f;
        }

        /// <summary>
        /// Returns the slot a pawn ID hashes to in this table. Exposed so diagnostics can construct deliberate collisions.
        /// </summary>
        /// <param name="pawnId">The pawn ID to hash.</param>
        /// <returns>The natural (root) slot index of the ID.</returns>
        public int NaturalSlotOf(int pawnId)
        {
            return (int)ComputeBucketIndex(pawnId, Volatile.Read(ref activeBuffer).Mask);
        }

        #endregion

        #region 7. ALGORITHMIC CLUSTER SWEEPS (ALGORITHM R) & RESIZE

        /// <summary>
        /// Internal implementation of backward-shift deletion (Algorithm R) for evicting a pawn entry from the table.
        /// </summary>
        private bool EvictInternal(int pawnId)
        {
            TableBuffer buffer = Volatile.Read(ref this.activeBuffer);
            int[] ids = buffer.PawnIds;
            float[] offsets = buffer.Offsets;
            int[] stateFlags = buffer.StateFlags;
            float[] finalCapacities = buffer.FinalCapacities;
            uint mask = buffer.Mask;

            uint baseSlot = ComputeBucketIndex(pawnId, mask);
            int targetSlot = -1;

            // Step 1: Locate the target slot within the bounded probe chain
            for (uint i = 0; i < MaxProbeSteps; i++)
            {
                uint slot = (baseSlot + i) & mask;
                int candidateId = ids[slot];

                if (candidateId == pawnId)
                {
                    targetSlot = (int)slot;
                    break;
                }

                if (candidateId == 0)
                {
                    return false;
                }
            }

            if (targetSlot == -1) return false;

            // Step 2: Backward-Shift Deletion across the collision cluster (Algorithm R)
            // BREAKPOINT ANCHOR: Backward-Shift Deletion across the collision cluster
            uint emptySlot = (uint)targetSlot;
            uint scanSlot = (emptySlot + 1) & mask;

            while (true)
            {
                int candidateId = ids[scanSlot];
                if (candidateId == 0) break;

                uint probeDistance = (scanSlot - emptySlot) & mask;
                if (probeDistance >= MaxProbeSteps) break;

                uint naturalHash = ComputeBucketIndex(candidateId, mask);

                uint distToEmpty = (emptySlot - naturalHash) & mask;
                uint distToCurrent = (scanSlot - naturalHash) & mask;

                if (distToEmpty < distToCurrent)
                {
                    offsets[emptySlot] = offsets[scanSlot];
                    stateFlags[emptySlot] = stateFlags[scanSlot];
                    finalCapacities[emptySlot] = finalCapacities[scanSlot];
                    ids[emptySlot] = candidateId;

                    emptySlot = scanSlot;
                }

                scanSlot = (scanSlot + 1) & mask;
            }

            // Step 3: Zero out the terminal vacant slot and decrement active occupancy
            ids[emptySlot] = 0;
            offsets[emptySlot] = 0f;
            stateFlags[emptySlot] = 0;
            finalCapacities[emptySlot] = 0f;

            if (occupiedSlots > 0)
            {
                occupiedSlots--;
            }

            return true;
        }

        /// <summary>
        /// Computes the smallest target allowed by the low-watermark policy and attempts a lossless contraction.
        /// </summary>
        /// <param name="logEvent">Receives resize telemetry to emit once the SeqLock write window closes.</param>
        private void ContractToLoadTarget(ref MutationLogEvent logEvent)
        {
            TableBuffer buffer = Volatile.Read(ref this.activeBuffer);
            int targetCapacity = buffer.Capacity;
            if (targetCapacity <= minConfiguredCapacity ||
                occupiedSlots > (int)(targetCapacity * LowWatermarkRatio))
            {
                return;
            }

            while (targetCapacity > minConfiguredCapacity &&
                occupiedSlots <= (int)(targetCapacity * LowWatermarkRatio))
            {
                targetCapacity >>= 1;
            }

            // BREAKPOINT ANCHOR: Single-Publication Contraction After Eviction Burst
            if (targetCapacity < buffer.Capacity)
            {
                ResizeInternal(targetCapacity, ref logEvent);
            }
        }

        /// <summary>
        /// Rehashes into private candidate buffers under the active SeqLock mutation window. Both expansions and contractions
        /// step up to larger power-of-two candidates when collision clusters exceed the probe limit; no buffer is published
        /// unless every entry fits, and existing snapshots are retained intact if no candidate capacity suffices.
        /// </summary>
        /// <param name="newCapacity">The new capacity to resize the table to. Must be a power of two and within configured bounds.</param>
        /// <param name="logEvent">Receives resize telemetry or deferred warning details to emit after the SeqLock window closes.</param>
        private void ResizeInternal(int newCapacity, ref MutationLogEvent logEvent)
        {
            TableBuffer oldBuffer = Volatile.Read(ref this.activeBuffer);
            int oldCapacity = oldBuffer.Capacity;

            if (newCapacity < minConfiguredCapacity || newCapacity > MaxCapacity || newCapacity == oldCapacity) return;
            if ((newCapacity & (newCapacity - 1)) != 0) return;

            int[] oldPawnIds = oldBuffer.PawnIds;
            float[] oldOffsets = oldBuffer.Offsets;
            int[] oldStateFlags = oldBuffer.StateFlags;
            float[] oldFinalCapacities = oldBuffer.FinalCapacities;

            int candidateCapacity = newCapacity;
            while (true)
            {
                TableBuffer newBuffer = new TableBuffer(candidateCapacity);
                int[] newPawnIds = newBuffer.PawnIds;
                float[] newOffsets = newBuffer.Offsets;
                int[] newStateFlags = newBuffer.StateFlags;
                float[] newFinalCapacities = newBuffer.FinalCapacities;
                uint newMask = newBuffer.Mask;
                bool fits = true;

                for (int i = 0; i < oldCapacity; i++)
                {
                    int id = oldPawnIds[i];
                    if (id <= 0) continue;

                    uint baseSlot = ComputeBucketIndex(id, newMask);
                    bool inserted = false;
                    for (uint step = 0; step < MaxProbeSteps; step++)
                    {
                        uint slot = (baseSlot + step) & newMask;
                        if (newPawnIds[slot] == 0)
                        {
                            newPawnIds[slot] = id;
                            newOffsets[slot] = oldOffsets[i];
                            newStateFlags[slot] = oldStateFlags[i];
                            newFinalCapacities[slot] = oldFinalCapacities[i];
                            inserted = true;
                            break;
                        }
                    }

                    if (!inserted)
                    {
                        fits = false;
                        break;
                    }
                }

                // BREAKPOINT ANCHOR: Lossless Snapshot Buffer Publication
                if (fits)
                {
                    expansionBlocked = false;
                    if (candidateCapacity < MaxCapacity)
                    {
                        hasLoggedHighWaterWarning = false;
                    }
                    Volatile.Write(ref this.activeBuffer, newBuffer);
                    if (forwardTelemetry)
                    {
                        logEvent.HasResize = true;
                        logEvent.OldCapacity = oldCapacity;
                        logEvent.NewCapacity = candidateCapacity;
                        logEvent.Occupied = occupiedSlots;
                        logEvent.LoadPercent = ((float)occupiedSlots / oldCapacity) * 100f;
                    }
                    return;
                }

                if (newCapacity < oldCapacity && (candidateCapacity << 1) < oldCapacity)
                {
                    candidateCapacity <<= 1;
                    continue;
                }

                if (newCapacity > oldCapacity && candidateCapacity < MaxCapacity)
                {
                    candidateCapacity <<= 1;
                    continue;
                }

                if (newCapacity > oldCapacity)
                {
                    expansionBlocked = true;
                    if (forwardTelemetry)
                    {
                        logEvent.WarningKey = "Registry.SnapshotExpansion";
                        logEvent.WarningMessage = "SnapshotTable expansion was deferred because collision clusters exceed the probe limit up to maximum capacity; all existing snapshots were retained.";
                    }
                    return;
                }

                if (forwardTelemetry)
                {
                    logEvent.WarningKey = "Registry.SnapshotContraction";
                    logEvent.WarningMessage = "SnapshotTable contraction was deferred because collision clusters exceed the probe limit; all existing snapshots were retained.";
                }
                return;
            }
        }

        /// <summary>
        /// Evaluates table load factor against the high-water threshold and records throttled diagnostic telemetry warnings
        /// to be emitted after the SeqLock mutation window closes.
        /// </summary>
        /// <param name="logEvent">Receives high-water warning details when crossed.</param>
        private void CheckHighWaterDiagnostics(ref MutationLogEvent logEvent)
        {
            TableBuffer buffer = Volatile.Read(ref this.activeBuffer);
            int cap = buffer.Capacity;
            if (cap >= MaxCapacity && occupiedSlots >= (int)(cap * 0.75f))
            {
                if (!hasLoggedHighWaterWarning)
                {
                    hasLoggedHighWaterWarning = true;
                    logEvent.WarningKey = "Performance.SnapshotTable";
                    logEvent.WarningMessage = $"Dynamic SnapshotTable reached maximum capacity ({MaxCapacity}) with high load factor ({(OccupancyPercentage):F1}%). Probing depth may increase.";
                }
            }
            else if (hasLoggedHighWaterWarning && occupiedSlots < (int)(cap * 0.60f))
            {
                hasLoggedHighWaterWarning = false;
            }
        }

        /// <summary>
        /// Emits any buffered mutation telemetry outside the active SeqLock write window.
        /// </summary>
        /// <param name="logEvent">The deferred log payload populated inside the mutation window.</param>
        private static void EmitMutationLog(in MutationLogEvent logEvent)
        {
            if (logEvent.HasClear)
            {
                PerformanceReport.SnapshotTableCleared(logEvent.ClearedCount, logEvent.RestoredCapacity);
            }

            if (logEvent.HasResize)
            {
                PerformanceReport.SnapshotTableCapacityChanged(
                    logEvent.OldCapacity,
                    logEvent.NewCapacity,
                    logEvent.Occupied,
                    logEvent.LoadPercent);
            }

            if (!string.IsNullOrEmpty(logEvent.WarningKey))
            {
                OHLog.Warn(logEvent.WarningKey, null, logEvent.WarningMessage);
            }
        }

        #endregion

        #region 8. HASHING PRIMITIVES & PRIVATE HELPERS

        /// <summary>
        /// Single canonical bucket-index function combining cascaded 9-bit upper-bit folding with Knuth multiplicative hashing.
        /// Preserves golden-ratio low-discrepancy Weyl spacing, eliminates power-of-two stride collapse, and splits buckets orthogonally across resizes.
        /// </summary>
        /// <param name="pawnId">The pawn's unique identifier.</param>
        /// <param name="mask">Bitmask equal to <c>Capacity - 1</c>.</param>
        /// <returns>The natural bucket index in <c>[0, Capacity - 1]</c>.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static uint ComputeBucketIndex(int pawnId, uint mask)
        {
            uint h = (uint)pawnId;
            h ^= h >> 9;
            h ^= h >> 18;
            return (h * HashMultiplier) & mask;
        }

        /// <summary>
        /// Short exponential spin so a reader that collided with an in-flight writer does not burn all of its retries instantly.
        /// </summary>
        /// <param name="retry">The zero-based retry number about to be attempted.</param>
        private static void BackOffBeforeRetry(int retry)
        {
            Thread.SpinWait(32 << Math.Min(retry, 6));
        }

        #endregion
    }
}