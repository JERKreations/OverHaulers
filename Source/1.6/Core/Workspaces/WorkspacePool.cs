using System;
using System.Collections.Generic;
using System.Threading;

namespace OverHaulers
{
    /// <summary>
    /// [CACHE-04] THREAD-STATIC WORKSPACE POOL
    /// Provides thread-local scratchpad reuse; initialization, buffer growth and pool-depth overflow can allocate.
    /// Replaces complex pooling arrays with high-speed ThreadStatic buffers, guarded against memory leaks.
    /// Resides under Source/Core/Workspaces/.
    /// </summary>
    public static class WorkspacePool
    {
        #region 1. CONSTANTS, ENUMS & STRUCTS

        /// <summary>Maximum recursion/nesting depth for thread-local workspaces (e.g. cross-pawn evaluations).</summary>
        public const int MaxWorkspacePoolDepth = 4;

        /// <summary>
        /// Threshold count of registered workspace references before triggering an automatic dead reference sweep.
        /// Prevents weak reference accumulation from transient worker threads without per-tick overhead.
        /// </summary>
        public const int DynamicCleanupWatermark = 16;

        /// <summary>
        /// Lightweight IDisposable lease wrapper for <see cref="AnatomicalWorkspace"/>
        /// to provide deterministic release via C# using blocks without boxing.
        /// Leases must be disposed on the thread that acquired them.
        /// </summary>
        public struct WorkspaceLease : IDisposable
        {
            public readonly AnatomicalWorkspace Workspace;
            private readonly ulong leaseGeneration;
            private bool isDisposed;

            public WorkspaceLease(AnatomicalWorkspace workspace)
            {
                Workspace = workspace;
                leaseGeneration = workspace != null ? workspace.LeaseGeneration : 0;
                isDisposed = false;
            }

            public void Dispose()
            {
                if (!isDisposed)
                {
                    isDisposed = true;
                    if (Workspace != null)
                    {
                        ReleaseWorkspace(Workspace, leaseGeneration);
                    }
                }
            }
        }

        #endregion

        #region 2. STATIC STATE, THREAD-LOCAL POOLS & LOCKS

        /// <summary>Thread-local pool array for isolated workspaces per thread.</summary>
        [ThreadStatic]
        private static AnatomicalWorkspace[] threadWorkspaces;

        /// <summary>Thread-local bitmask tracking leased workspace slots in constant time.</summary>
        [ThreadStatic]
        private static uint allocatedSlotMask;

        [ThreadStatic]
        private static int activeLeaseCount;

        [ThreadStatic]
        private static int threadPoolGeneration;

        private static int poolGeneration;

        /// <summary>Synchronization root for cross-thread tracking and mass invalidation.</summary>
        private static readonly object syncRoot = new object();

        /// <summary>Registry of workspaces registered since the latest pool reset, held by weak reference.</summary>
        private static readonly List<System.WeakReference<AnatomicalWorkspace>> allWorkspaces = 
            new List<System.WeakReference<AnatomicalWorkspace>>();

        #endregion

        #region 3. PUBLIC CANONICAL LEASE API

        /// <summary>
        /// Leases a workspace wrapped in a deterministic <see cref="WorkspaceLease"/> token.
        /// Single public canonical entry point enforcing RAII scope discipline.
        /// </summary>
        /// <returns>A disposable lease token containing the leased workspace.</returns>
        public static WorkspaceLease LeaseWorkspace()
        {
            return new WorkspaceLease(GetWorkspaceInternal());
        }

        #endregion

        #region 4. INTERNAL LEASE & RELEASE ENGINE

        /// <summary>
        /// Retrieves or instantiates a clean thread-local <see cref="AnatomicalWorkspace"/> instance.
        /// Finds the first unallocated slot in constant time using a bitmask.
        /// </summary>
        /// <returns>A cleared and ready-to-use <see cref="AnatomicalWorkspace"/>.</returns>
        internal static AnatomicalWorkspace GetWorkspaceInternal()
        {
            RefreshThreadPoolIfIdle();

            if (threadWorkspaces == null)
            {
                threadWorkspaces = new AnatomicalWorkspace[MaxWorkspacePoolDepth];
            }

            for (int i = 0; i < MaxWorkspacePoolDepth; i++)
            {
                uint mask = 1u << i;
                if ((allocatedSlotMask & mask) == 0)
                {
                    allocatedSlotMask |= mask;
                    AnatomicalWorkspace ws = threadWorkspaces[i];
                    if (ws == null)
                    {
                        int fallbackCapacity = Math.Max(AnatomicalWorkspace.DefaultWorkspaceCapacity, TopologyLayoutCompiler.GlobalMaxPartCount);
                        ws = new AnatomicalWorkspace(fallbackCapacity);
                        threadWorkspaces[i] = ws;

                        lock (syncRoot)
                        {
                            allWorkspaces.Add(new System.WeakReference<AnatomicalWorkspace>(ws));
                            if (allWorkspaces.Count > DynamicCleanupWatermark)
                            {
                                SweepDeadReferencesLocked();
                            }
                        }
                    }

                    ws.Clear();
                    ws.ActiveLeaseSlot = i;
                    ws.LeaseGeneration = unchecked(ws.LeaseGeneration + 1);
                    ws.IsLeased = true;
                    activeLeaseCount++;
                    return ws;
                }
            }

            // Pool depth exceeded: allocate an unpooled fallback workspace instance
            OHLog.Warn("Solver.WorkspacePool", null, 
                $"Workspace pool depth exceeded ({MaxWorkspacePoolDepth}). Allocated unpooled fallback workspace.");

            int capacity = Math.Max(AnatomicalWorkspace.DefaultWorkspaceCapacity, TopologyLayoutCompiler.GlobalMaxPartCount);
            AnatomicalWorkspace unpooledWs = new AnatomicalWorkspace(capacity);
            unpooledWs.ActiveLeaseSlot = -1;
            unpooledWs.LeaseGeneration = 1;
            unpooledWs.IsLeased = true;
            activeLeaseCount++;

            lock (syncRoot)
            {
                allWorkspaces.Add(new System.WeakReference<AnatomicalWorkspace>(unpooledWs));
                if (allWorkspaces.Count > DynamicCleanupWatermark)
                {
                    SweepDeadReferencesLocked();
                }
            }

            return unpooledWs;
        }

        /// <summary>
        /// Releases a leased workspace and clears its bitmask reservation.
        /// Completely safe against out-of-order disposals.
        /// </summary>
        /// <param name="workspace">The workspace instance to release.</param>
        /// <param name="leaseGeneration">The generation captured when the workspace was leased.</param>
        internal static void ReleaseWorkspace(AnatomicalWorkspace workspace, ulong leaseGeneration)
        {
            // BREAKPOINT ANCHOR: Reject Stale Workspace Lease Copies
            if (workspace == null || !workspace.IsLeased || workspace.LeaseGeneration != leaseGeneration) return;

            int slot = workspace.ActiveLeaseSlot;
            workspace.Clear(); // Sets IsLeased = false and ActiveLeaseSlot = -1

            if (slot >= 0 && slot < MaxWorkspacePoolDepth)
            {
                allocatedSlotMask &= ~(1u << slot);
            }

            activeLeaseCount--;
            RefreshThreadPoolIfIdle();
        }

        #endregion

        #region 5. GARBAGE SWEEP & LIFECYCLE MANAGEMENT

        /// <summary>
        /// Internal sweep executing strictly within an existing syncRoot lock.
        /// Prunes collected ThreadStatic workspace references in-place from back to front.
        /// </summary>
        private static void SweepDeadReferencesLocked()
        {
            for (int i = allWorkspaces.Count - 1; i >= 0; i--)
            {
                if (!allWorkspaces[i].TryGetTarget(out _))
                {
                    allWorkspaces.RemoveAt(i);
                }
            }
        }

        /// <summary>
        /// Invalidates thread-local pools without modifying workspaces held by active leases.
        /// Each thread resets its pool after its final lease is released or before its next lease.
        /// </summary>
        public static void ClearPools()
        {
            lock (syncRoot)
            {
                Interlocked.Increment(ref poolGeneration);
                allWorkspaces.Clear();
            }

            RefreshThreadPoolIfIdle();
        }

        private static void RefreshThreadPoolIfIdle()
        {
            int currentGeneration = Volatile.Read(ref poolGeneration);
            if (threadPoolGeneration == currentGeneration || activeLeaseCount != 0) return;

            // BREAKPOINT ANCHOR: Defer Pool Reset Until Local Leases Complete
            if (threadWorkspaces != null)
            {
                for (int i = 0; i < threadWorkspaces.Length; i++)
                {
                    threadWorkspaces[i]?.ResetBuffersToBaseline();
                }
            }

            allocatedSlotMask = 0;
            threadWorkspaces = null;
            threadPoolGeneration = currentGeneration;
        }

        /// <summary>
        /// Counts live workspaces registered since the latest pool reset.
        /// Workspaces retained by an active lease across a reset are not included.
        /// </summary>
        /// <returns>The number of live, registered workspace instances.</returns>
        public static int GetAllocatedWorkspaceCount()
        {
            // BREAKPOINT ANCHOR: Active Workspace Count Query
            lock (syncRoot)
            {
                int count = 0;
                for (int i = 0; i < allWorkspaces.Count; i++)
                {
                    if (allWorkspaces[i].TryGetTarget(out _))
                    {
                        count++;
                    }
                }
                return count;
            }
        }

        #endregion
    }
}