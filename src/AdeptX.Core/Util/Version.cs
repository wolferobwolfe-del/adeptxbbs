// AdeptXBBS for Windows - (C)opyright 2026 by Robert Wolfe & Lone Wolfe Software.
using System;
using System.IO;
using System.Reflection;

namespace AdeptX
{
    public static class Version
    {
        public const string Short = "1.20a1";
        public const string Long = "1.20 Alpha-1";
        public const string Product = "AdeptXBBS for Windows";
        public const string Copyright = "(C)opyright 2026 by Robert Wolfe & Lone Wolfe Software. All Rights Reserved.";
        public const string Credits = "Program Written by Robert Wolfe <rwolfe@twc.com>";
        public const string Support = "Support BBS - <http://brinkbbs.org>";
        public const string Heritage = "Clean-room Windows edition of AdeptXBBS (AdeptSoft, portions (c) 1991-1994 M. Kimes).";
        public static string Platform => (Environment.Is64BitProcess ? "Win64" : "Win32");
        public static DateTime BuildTime
        {
            get
            {
                try { return File.GetLastWriteTime(Assembly.GetExecutingAssembly().Location); } catch { return DateTime.MinValue; }
            }
        }
        public static string Banner => $"{Product} v{Long} ({Platform}, built {BuildTime:yyyy-MM-dd HH:mm})";
    }
}
