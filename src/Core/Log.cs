// 拾档 · ShiDang — Core 模块：统一日志
// 从 IASearch.cs 迁出（Day 2 架构基线）。行为不变：按天切文件、追加写、失败静默。
using System;
using System.IO;
using System.Text;

namespace ShiDang
{
    internal static class Log
    {
        static readonly object Gate = new object();
        public static string Dir;

        public static void Info(string msg) { Write("INFO", msg); }
        public static void Warn(string msg) { Write("WARN", msg); }
        public static void Error(string msg, Exception ex = null)
        {
            Write("ERROR", msg + (ex == null ? "" : " :: " + ex.GetType().Name + ": " + ex.Message + "\n" + ex.StackTrace));
        }

        static void Write(string level, string msg)
        {
            try
            {
                if (string.IsNullOrEmpty(Dir)) return;
                Directory.CreateDirectory(Dir);
                var path = Path.Combine(Dir, "app-" + DateTime.Now.ToString("yyyyMMdd") + ".log");
                var line = DateTime.Now.ToString("HH:mm:ss.fff") + " [" + level + "] " + msg + Environment.NewLine;
                lock (Gate) File.AppendAllText(path, line, Encoding.UTF8);
            }
            catch { }
        }
    }
}
