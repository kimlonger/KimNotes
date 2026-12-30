using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace KimNotes.Windows.Runtime
{
    internal static class MutexOwner
    {
        private const uint ProbeTimeoutMilliseconds = 180;
        private const int MaxWaitChainNodes = 16;
        private const int MutexNode = 3;
        private const int ThreadNode = 8;
        private const uint WaitObject = 0;
        private const uint WaitAbandoned = 0x80;

        internal static int FindProcessId(Mutex mutex)
        {
            var session = OpenThreadWaitChainSession(0, IntPtr.Zero);
            if (session == IntPtr.Zero) return 0;
            try
            {
                var mutexHandle = mutex.SafeWaitHandle;
                uint waiterId = 0;
                using (var ready = new ManualResetEventSlim())
                {
                    var waiter = new Thread(() =>
                    {
                        waiterId = GetCurrentThreadId();
                        ready.Set();
                        // WCT can identify an owner when a thread waits on exactly one native mutex.
                        uint result = WaitForSingleObject(mutexHandle, ProbeTimeoutMilliseconds);
                        if (result == WaitObject || result == WaitAbandoned) ReleaseMutex(mutexHandle);
                    }) { IsBackground = true };
                    waiter.SetApartmentState(ApartmentState.MTA);
                    waiter.Start();
                    try
                    {
                        if (!ready.Wait((int)ProbeTimeoutMilliseconds)) return 0;
                        var chain = new WaitChainNode[MaxWaitChainNodes];
                        while (waiter.IsAlive)
                        {
                            uint count = MaxWaitChainNodes;
                            if (GetThreadWaitChain(session, IntPtr.Zero, 0, waiterId, ref count, chain, out _) &&
                                count >= 3 && chain[0].Type == ThreadNode && chain[0].ThreadId == waiterId &&
                                chain[1].Type == MutexNode && chain[2].Type == ThreadNode && waiter.IsAlive)
                                return chain[2].ProcessId;
                            Thread.Sleep(10);
                        }
                        return 0;
                    }
                    finally { waiter.Join(); }
                }
            }
            finally { CloseThreadWaitChainSession(session); }
        }

        // WAITCHAIN_NODE_INFO stores lock and thread fields in a native union. Its full size
        // includes the lock name buffer, even when reading only thread IDs from the union.
        [StructLayout(LayoutKind.Explicit, Size = 280)]
        private struct WaitChainNode
        {
            [FieldOffset(0)] internal int Type;
            [FieldOffset(8)] internal int ProcessId;
            [FieldOffset(12)] internal uint ThreadId;
        }

        [DllImport("advapi32.dll")]
        private static extern IntPtr OpenThreadWaitChainSession(uint flags, IntPtr callback);

        [DllImport("advapi32.dll")]
        private static extern void CloseThreadWaitChainSession(IntPtr session);

        [DllImport("advapi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetThreadWaitChain(IntPtr session, IntPtr context, uint flags, uint threadId,
            ref uint count, [Out] WaitChainNode[] nodes, [MarshalAs(UnmanagedType.Bool)] out bool isCycle);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("kernel32.dll")]
        private static extern uint WaitForSingleObject(SafeWaitHandle handle, uint milliseconds);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ReleaseMutex(SafeWaitHandle handle);
    }
}
