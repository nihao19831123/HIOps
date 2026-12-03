using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace HIOps.EndpointSensor.Core
{
    /// <summary>
    /// 临床报错窗口原生取证与 OCR 识别引擎
    /// 深入遍历 #32770 错误对话框与控件文本，精准提取 ORA-00054、5xx 网关超时等核心错误码
    /// </summary>
    public static class NativeOcrEngine
    {
        private delegate bool EnumWindowProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessage(IntPtr hWnd, uint Msg, IntPtr wParam, StringBuilder lParam);

        private const uint WM_GETTEXT = 0x000D;
        private const uint WM_GETTEXTLENGTH = 0x000E;

        private static readonly Regex ClinicalPattern = new Regex(
            @"(ORA-\d{4,5}|50[0-4]|SocketTimeoutException|NullReferenceException|WebException|Deadlock|死锁|超时|资源正忙)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>
        /// 从指定的报错窗口中提取真实错误码与报错文本
        /// </summary>
        public static string ExtractDialogErrorText(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return null;

            var collectedTexts = new List<string>();
            try
            {
                // 1. 获取主窗口标题与文本
                var mainSb = new StringBuilder(512);
                if (GetWindowText(hWnd, mainSb, 512) > 0)
                {
                    collectedTexts.Add(mainSb.ToString());
                }

                // 2. 枚举子控件 (遍历 Static / Edit 文本)
                EnumChildWindows(hWnd, (childHwnd, lParam) =>
                {
                    try
                    {
                        var classSb = new StringBuilder(64);
                        GetClassName(childHwnd, classSb, 64);
                        string cls = classSb.ToString();

                        // 优先针对 Static (提示文字) 与 Edit (报错详情框)
                        if (cls.IndexOf("Static", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            cls.IndexOf("Edit", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            var textSb = new StringBuilder(1024);
                            if (GetWindowText(childHwnd, textSb, 1024) > 0)
                            {
                                string txt = textSb.ToString().Trim();
                                if (!string.IsNullOrEmpty(txt) && !collectedTexts.Contains(txt))
                                {
                                    collectedTexts.Add(txt);
                                }
                            }
                        }
                    }
                    catch { }
                    return true;
                }, IntPtr.Zero);
            }
            catch { }

            if (collectedTexts.Count == 0) return null;

            string fullText = string.Join(" | ", collectedTexts);
            var match = ClinicalPattern.Match(fullText);
            if (match.Success)
            {
                return fullText;
            }

            return fullText.Length > 200 ? fullText.Substring(0, 200) : fullText;
        }

        /// <summary>
        /// 从已提取的报错文本中精准提炼核心错误代码 (如 ORA-00054)
        /// </summary>
        public static string ExtractErrorCode(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var match = ClinicalPattern.Match(text);
            return match.Success ? match.Value.ToUpperInvariant() : string.Empty;
        }
    }
}
