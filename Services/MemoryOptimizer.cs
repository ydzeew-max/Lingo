using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Lingo.Services
{
    public static class MemoryOptimizer
    {
        [DllImport("kernel32.dll", EntryPoint = "SetProcessWorkingSetSize", SetLastError = true)]
        private static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr minimumWorkingSetSize, IntPtr maximumWorkingSetSize);

        public static void TrimMemory()
        {
            try
            {
                // 1. Release static offline dictionary cache and native WinRT OCR engine cache
                OfflineDictionaryService.ClearCache();
                OcrService.ClearEngineCache();

                // 2. Full GC collection including LOH compaction
                GC.Collect(2, GCCollectionMode.Aggressive, true, true);
                GC.WaitForPendingFinalizers();
                GC.Collect(2, GCCollectionMode.Aggressive, true, true);

                // 3. Immediately trim unreferenced Working Set pages back to Windows OS
                var handle = Process.GetCurrentProcess().Handle;
                SetProcessWorkingSetSize(handle, (IntPtr)(-1), (IntPtr)(-1));
            }
            catch { }
        }
    }
}
