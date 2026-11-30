// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Htet Yar Zar (ထက်ရာဇာ), Department of Geology, Kyaukse University, Kyaukse, Myanmar.

using System;
using System.IO;
using System.Text;

namespace MyanmarSpellChecker.Core.Models
{
    /// <summary>
    /// User-configurable proofing preferences persisted locally under
    /// <c>%LocalAppData%\MyanmarSpellChecker\proofing_options.cfg</c> and shared across Word, Excel, and PowerPoint.
    /// </summary>
    public sealed class ProofingUserOptions
    {
        /// <summary>
        /// When <c>true</c> (default), personal names introduced by Burmese, ethnic, monastic, academic, or military titles
        /// (e.g. ဦး, ဒေါ်, ဒေါက်တာ, ကို, မောင်, မ, ဆရာတော်, အရှင်, စိုင်း, နန်း, စော, နော်, နိုင်, မိ, ပါမောက္ခ, ဗိုလ်...)
        /// are exempted from spelling/context/style warnings while still catching genuine Unicode keystroke bugs
        /// (such as 'ဦး ➔ ဦး' or digit-zero '၀င်း ➔ ဝင်း'). Users can toggle this <c>false</c> when proofreading rosters.
        /// </summary>
        public bool IgnorePersonalNames { get; set; } = true;

        /// <summary>
        /// When <c>true</c>, even clean word-wrap boundary Zero-Width Spaces (<c>U+200B</c>) in Word and PowerPoint
        /// are highlighted with a Purple wavy underline (marked unchecked in Fix All so intentional wrap ZWSPs stay safe).
        /// When <c>false</c> (default), Word/PowerPoint highlight broken/mid-word ZWSPs in Purple while Excel always highlights all cell ZWSPs.
        /// </summary>
        public bool ShowAllHiddenZwsp { get; set; } = false;

        public static string GetDefaultConfigPath()
        {
            string localRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "MyanmarSpellChecker");
            return Path.Combine(localRoot, "proofing_options.cfg");
        }

        public static ProofingUserOptions Load(string? configPath = null)
        {
            var opts = new ProofingUserOptions();
            try
            {
                string path = string.IsNullOrWhiteSpace(configPath) ? GetDefaultConfigPath() : configPath!;
                if (!File.Exists(path))
                    return opts;

                foreach (string rawLine in File.ReadAllLines(path, Encoding.UTF8))
                {
                    if (string.IsNullOrWhiteSpace(rawLine))
                        continue;
                    int eq = rawLine.IndexOf('=');
                    if (eq <= 0)
                        continue;
                    string key = rawLine.Substring(0, eq).Trim();
                    string val = rawLine.Substring(eq + 1).Trim();
                    if (string.Equals(key, "IgnorePersonalNames", StringComparison.OrdinalIgnoreCase) &&
                        bool.TryParse(val, out bool ign))
                    {
                        opts.IgnorePersonalNames = ign;
                    }
                    else if (string.Equals(key, "ShowAllHiddenZwsp", StringComparison.OrdinalIgnoreCase) &&
                             bool.TryParse(val, out bool showAll))
                    {
                        opts.ShowAllHiddenZwsp = showAll;
                    }
                }
            }
            catch { }
            return opts;
        }

        public void Save(string? configPath = null)
        {
            try
            {
                string path = string.IsNullOrWhiteSpace(configPath) ? GetDefaultConfigPath() : configPath!;
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                string content =
                    "IgnorePersonalNames=" + (IgnorePersonalNames ? "true" : "false") + Environment.NewLine +
                    "ShowAllHiddenZwsp=" + (ShowAllHiddenZwsp ? "true" : "false") + Environment.NewLine;
                File.WriteAllText(path, content, Encoding.UTF8);
            }
            catch { }
        }
    }
}
