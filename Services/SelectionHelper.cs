using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using WpfApplication = System.Windows.Application;
using WpfClipboard = System.Windows.Clipboard;

namespace Lingo.Services
{
    public static class SelectionHelper
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct GUITHREADINFO
        {
            public int cbSize;
            public int flags;
            public IntPtr hwndActive;
            public IntPtr hwndFocus;
            public IntPtr hwndCapture;
            public IntPtr hwndMenuOwner;
            public IntPtr hwndMoveSize;
            public IntPtr hwndCaret;
            public RECT rcCaret;
        }

        [DllImport("user32.dll")]
        public static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

        [DllImport("user32.dll")]
        private static extern uint MapVirtualKey(uint uCode, uint uMapType);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern bool GetGUIThreadInfo(uint idThread, ref GUITHREADINFO lpgui);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern uint GetClipboardSequenceNumber();

        private const uint KEYEVENTF_KEYUP = 0x0002;

        private const byte VK_MENU = 0x12;     // Alt
        private const byte VK_LMENU = 0xA4;    // Left Alt
        private const byte VK_RMENU = 0xA5;    // Right Alt
        private const byte VK_CONTROL = 0x11;  // Ctrl
        private const byte VK_LCONTROL = 0xA2; // Left Ctrl
        private const byte VK_RCONTROL = 0xA3; // Right Ctrl
        private const byte VK_SHIFT = 0x10;    // Shift
        private const byte VK_LSHIFT = 0xA0;   // Left Shift
        private const byte VK_RSHIFT = 0xA1;   // Right Shift
        private const byte VK_C = 0x43;        // 'C'
        private const byte VK_V = 0x56;        // 'V'
        private const byte VK_Q = 0x51;        // 'Q'

        private const uint WM_COPY = 0x0301;

        /// <summary>
        /// Captures currently selected text from any active application (browsers, Electron/VS Code, Word, chats, etc.)
        /// </summary>
        public static async Task<string> TryGetSelectedTextAsync(IntPtr targetHwnd)
        {
            string? backupClipboard = null;

            try
            {
                // Yield so WM_HOTKEY finishes returning to OS
                await Task.Delay(15);

                // 1. Tap Ctrl while Alt is held to suppress Windows/Electron top Menu Bar (SC_KEYMENU)
                TapKey(VK_CONTROL);

                // 2. Wait until user physically releases Alt and Q (up to 650ms)
                for (int i = 0; i < 44; i++)
                {
                    bool altDown = (GetAsyncKeyState(VK_MENU) & 0x8000) != 0 ||
                                   (GetAsyncKeyState(VK_LMENU) & 0x8000) != 0 ||
                                   (GetAsyncKeyState(VK_RMENU) & 0x8000) != 0;
                    bool qDown = (GetAsyncKeyState(VK_Q) & 0x8000) != 0;

                    if (!altDown && !qDown)
                        break;

                    await Task.Delay(15);
                }

                // Force release all modifier keys in OS state
                ReleaseAllModifiers();
                await Task.Delay(20);

                // Ensure target window still has focus before copying
                if (targetHwnd != IntPtr.Zero && GetForegroundWindow() != targetHwnd)
                {
                    SetForegroundWindow(targetHwnd);
                    await Task.Delay(25);
                }

                // 3. Backup current clipboard and clear it so any text appearing is guaranteed from this selection
                uint seqBefore = GetClipboardSequenceNumber();
                WpfApplication.Current.Dispatcher.Invoke(() =>
                {
                    backupClipboard = TryReadClipboardText();
                    TryClearClipboard();
                });

                // 4. Pass 1: Send timed Ctrl+C (with realistic delays for Chromium/Electron multi-process IPC)
                await SendTimedCtrlKeyAsync(VK_C);

                string captured = await PollClipboardTextAsync(maxWaitMs: 180);
                if (!string.IsNullOrWhiteSpace(captured))
                {
                    return captured.Trim();
                }

                // 5. Pass 2: Send WM_COPY to focused child control + second timed Ctrl+C
                TrySendWmCopy(targetHwnd);
                ReleaseAllModifiers();
                await Task.Delay(25);
                await SendTimedCtrlKeyAsync(VK_C);

                captured = await PollClipboardTextAsync(maxWaitMs: 180);
                if (!string.IsNullOrWhiteSpace(captured))
                {
                    return captured.Trim();
                }

                // 6. Nothing was selected -> restore previous clipboard text
                if (!string.IsNullOrEmpty(backupClipboard))
                {
                    WpfApplication.Current.Dispatcher.Invoke(() =>
                    {
                        TrySetClipboardText(backupClipboard);
                    });
                }
            }
            catch (Exception ex)
            {
                App.LogError($"TryGetSelectedTextAsync error: {ex.Message}");
            }

            return string.Empty;
        }

        private static async Task SendTimedCtrlKeyAsync(byte vkKey)
        {
            byte ctrlScan = (byte)MapVirtualKey(VK_CONTROL, 0);
            byte keyScan = (byte)MapVirtualKey(vkKey, 0);

            // Press Ctrl down
            keybd_event(VK_CONTROL, ctrlScan, 0, UIntPtr.Zero);
            keybd_event(VK_LCONTROL, ctrlScan, 0, UIntPtr.Zero);
            await Task.Delay(25);

            // Press target key down
            keybd_event(vkKey, keyScan, 0, UIntPtr.Zero);
            await Task.Delay(20);

            // Release target key
            keybd_event(vkKey, keyScan, KEYEVENTF_KEYUP, UIntPtr.Zero);
            await Task.Delay(15);

            // Release Ctrl
            keybd_event(VK_LCONTROL, ctrlScan, KEYEVENTF_KEYUP, UIntPtr.Zero);
            keybd_event(VK_CONTROL, ctrlScan, KEYEVENTF_KEYUP, UIntPtr.Zero);
        }

        private static void TapKey(byte vkKey)
        {
            byte scan = (byte)MapVirtualKey(vkKey, 0);
            keybd_event(vkKey, scan, 0, UIntPtr.Zero);
            keybd_event(vkKey, scan, KEYEVENTF_KEYUP, UIntPtr.Zero);
        }

        private static void ReleaseAllModifiers()
        {
            keybd_event(VK_Q, (byte)MapVirtualKey(VK_Q, 0), KEYEVENTF_KEYUP, UIntPtr.Zero);
            keybd_event(VK_LMENU, (byte)MapVirtualKey(VK_LMENU, 0), KEYEVENTF_KEYUP, UIntPtr.Zero);
            keybd_event(VK_RMENU, (byte)MapVirtualKey(VK_RMENU, 0), KEYEVENTF_KEYUP, UIntPtr.Zero);
            keybd_event(VK_MENU, (byte)MapVirtualKey(VK_MENU, 0), KEYEVENTF_KEYUP, UIntPtr.Zero);
            keybd_event(VK_LSHIFT, (byte)MapVirtualKey(VK_LSHIFT, 0), KEYEVENTF_KEYUP, UIntPtr.Zero);
            keybd_event(VK_RSHIFT, (byte)MapVirtualKey(VK_RSHIFT, 0), KEYEVENTF_KEYUP, UIntPtr.Zero);
            keybd_event(VK_SHIFT, (byte)MapVirtualKey(VK_SHIFT, 0), KEYEVENTF_KEYUP, UIntPtr.Zero);
            keybd_event(VK_LCONTROL, (byte)MapVirtualKey(VK_LCONTROL, 0), KEYEVENTF_KEYUP, UIntPtr.Zero);
            keybd_event(VK_RCONTROL, (byte)MapVirtualKey(VK_RCONTROL, 0), KEYEVENTF_KEYUP, UIntPtr.Zero);
            keybd_event(VK_CONTROL, (byte)MapVirtualKey(VK_CONTROL, 0), KEYEVENTF_KEYUP, UIntPtr.Zero);
        }

        private static async Task<string> PollClipboardTextAsync(int maxWaitMs)
        {
            int iterations = Math.Max(1, maxWaitMs / 20);
            for (int i = 0; i < iterations; i++)
            {
                await Task.Delay(20);
                string? text = null;
                WpfApplication.Current.Dispatcher.Invoke(() =>
                {
                    if (TryContainsClipboardText())
                    {
                        text = TryReadClipboardText();
                    }
                });

                if (!string.IsNullOrWhiteSpace(text))
                {
                    return text;
                }
            }
            return string.Empty;
        }

        private static void TrySendWmCopy(IntPtr foregroundHwnd)
        {
            try
            {
                if (foregroundHwnd == IntPtr.Zero) return;
                uint threadId = GetWindowThreadProcessId(foregroundHwnd, out _);
                var guiInfo = new GUITHREADINFO { cbSize = Marshal.SizeOf<GUITHREADINFO>() };
                if (GetGUIThreadInfo(threadId, ref guiInfo))
                {
                    IntPtr target = guiInfo.hwndFocus != IntPtr.Zero ? guiInfo.hwndFocus : foregroundHwnd;
                    SendMessage(target, WM_COPY, IntPtr.Zero, IntPtr.Zero);
                }
            }
            catch { }
        }

        private static bool TryContainsClipboardText()
        {
            for (int i = 0; i < 3; i++)
            {
                try
                {
                    return WpfClipboard.ContainsText();
                }
                catch
                {
                    Thread.Sleep(10);
                }
            }
            return false;
        }

        private static string? TryReadClipboardText()
        {
            for (int i = 0; i < 4; i++)
            {
                try
                {
                    if (WpfClipboard.ContainsText())
                    {
                        return WpfClipboard.GetText();
                    }
                    return null;
                }
                catch
                {
                    Thread.Sleep(12);
                }
            }
            return null;
        }

        private static void TryClearClipboard()
        {
            for (int i = 0; i < 3; i++)
            {
                try
                {
                    WpfClipboard.Clear();
                    return;
                }
                catch
                {
                    Thread.Sleep(10);
                }
            }
        }

        private static void TrySetClipboardText(string text)
        {
            for (int i = 0; i < 4; i++)
            {
                try
                {
                    WpfClipboard.SetText(text);
                    return;
                }
                catch
                {
                    Thread.Sleep(12);
                }
            }
        }

        /// <summary>
        /// Replaces the selected text in the target window by restoring its focus and sending Ctrl+V.
        /// </summary>
        public static async Task ReplaceSelectionAsync(IntPtr targetHwnd, string replacementText)
        {
            if (string.IsNullOrEmpty(replacementText) || targetHwnd == IntPtr.Zero)
                return;

            try
            {
                WpfApplication.Current.Dispatcher.Invoke(() =>
                {
                    TrySetClipboardText(replacementText);
                });

                SetForegroundWindow(targetHwnd);
                await Task.Delay(55);

                ReleaseAllModifiers();
                await Task.Delay(15);
                await SendTimedCtrlKeyAsync(VK_V);
            }
            catch (Exception ex)
            {
                App.LogError($"ReplaceSelectionAsync error: {ex.Message}");
            }
        }
    }
}
