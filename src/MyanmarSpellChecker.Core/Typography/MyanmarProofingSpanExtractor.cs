// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Htet Yar Zar (ထက်ရာဇာ)
// M.Sc. Part II Candidate in Geology (M.Sc. Part I Completed), Department of Geology, Kyaukse University
// Kyaukse, Mandalay Region, Myanmar. Preserving author attribution is mandatory under GPLv3 Section 7(b) (see NOTICE).

using System;
using System.Collections.Generic;

namespace MyanmarSpellChecker.Core.Typography
{
    public readonly struct MyanmarTextSpan
    {
        public int Start { get; }
        public int Length { get; }
        public string Text { get; }

        public MyanmarTextSpan(int start, int length, string text)
        {
            Start = start;
            Length = length;
            Text = text;
        }
    }

    /// <summary>
    /// Pure-managed Myanmar script span classifier and coalescer used by Office host add-ins
    /// to apply <c>NoProofing = 1</c> strictly onto Burmese text spans inside mixed Myanmar + English paragraphs
    /// while leaving English words (<c>Tiktok</c>, <c>Licencing</c>, <c>Thumainbayan</c>) 100% checked by Office's English spellchecker.
    /// </summary>
    public static class MyanmarProofingSpanExtractor
    {
        private const int MaxCoalescedSpanLength = 160;
        private const int MaxClusterCompletionTail = 36;
        private const int MaxBridgeNeutralChars = 12;

        /// <summary>
        /// Returns <c>true</c> when <paramref name="s"/>[<paramref name="index"/>] belongs to the middle or tail
        /// of an ongoing Myanmar orthographic syllable cluster (dependent vowels, medials, virama/stacked consonant,
        /// asat-killed final consonant, or tone/aukmyit marks) and therefore must never be split from its base consonant.
        /// </summary>
        public static bool IsMyanmarClusterContinuation(string s, int index)
        {
            if (string.IsNullOrEmpty(s) || index <= 0 || index >= s.Length)
                return false;

            char c = s[index];
            if (!IsMyanmarScriptCodePoint(c))
                return false;

            // Dependent medials, vowels, virama, asat, aukmyit, visarga, and Shan/Mon/Karen/Pali combining marks
            if ((c >= '\u102B' && c <= '\u103F') ||
                (c >= '\u1056' && c <= '\u1059') ||
                (c >= '\u105E' && c <= '\u1060') ||
                (c >= '\u1062' && c <= '\u1064') ||
                (c >= '\u1067' && c <= '\u106D') ||
                (c >= '\u1071' && c <= '\u1074') ||
                (c >= '\u1082' && c <= '\u108D') ||
                c == '\u108F' ||
                (c >= '\u109A' && c <= '\u109D') ||
                c == '\uAA70' ||
                (c >= '\uAA7B' && c <= '\uAA7D'))
            {
                return true;
            }

            // Subjoined consonant after Pali/Sanskrit virama U+1039 (pat-sint) or kinzi
            if (s[index - 1] == '\u1039')
                return true;

            // Coda consonant immediately killed by asat U+103A or followed by virama U+1039 (e.g. 'င်', 'င့်', 'င်း' inside 'ပေါင်း')
            if (index + 1 < s.Length && (s[index + 1] == '\u103A' || s[index + 1] == '\u1039'))
                return true;

            return false;
        }

        public static bool IsMyanmarScriptCodePoint(char c) =>
            (c >= '\u1000' && c <= '\u109F') ||
            (c >= '\uAA60' && c <= '\uAA7F') ||
            (c >= '\uA9E0' && c <= '\uA9FF');

        public static bool IsLatinLetter(char c) =>
            (c >= 'A' && c <= 'Z') ||
            (c >= 'a' && c <= 'z') ||
            (c >= '\u00C0' && c <= '\u024F');

        public static void ClassifyMyanmarAndLatinPresence(string? text, out bool hasMyanmar, out bool hasLatin)
        {
            hasMyanmar = false;
            hasLatin = false;
            if (string.IsNullOrEmpty(text))
                return;

            string s = text!;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (IsMyanmarScriptCodePoint(c))
                {
                    hasMyanmar = true;
                    if (hasLatin) return;
                }
                else if (IsLatinLetter(c))
                {
                    hasLatin = true;
                    if (hasMyanmar) return;
                }
            }
        }

        /// <summary>
        /// Extracts coalesced Burmese spans from mixed Myanmar + English text, bridging spaces and neutral punctuation
        /// ONLY when immediately followed by more Myanmar script characters (and never crossing Latin letters, tabs,
        /// control characters, or Word <c>^</c> Find escape tokens).
        /// </summary>
        public static List<MyanmarTextSpan> ExtractNonLatinMyanmarSpans(string? text)
        {
            var spans = new List<MyanmarTextSpan>(8);
            if (string.IsNullOrEmpty(text))
                return spans;

            string s = text!;
            int n = s.Length;
            int i = 0;

            while (i < n)
            {
                if (!IsMyanmarScriptCodePoint(s[i]))
                {
                    i++;
                    continue;
                }

                int spanStart = i;
                int lastMyanmarEnd = i + 1;
                i++;

                while (i < n && (i - spanStart) < MaxCoalescedSpanLength)
                {
                    char c = s[i];
                    if (IsMyanmarScriptCodePoint(c))
                    {
                        i++;
                        lastMyanmarEnd = i;
                        continue;
                    }

                    // Hard break on any Latin letter, control character (\t, \r, \n, \a, field markers), or Word Find '^'
                    if (IsLatinLetter(c) || c < ' ' || c == '^')
                        break;

                    // Tentatively peek across neutral spaces/digits/punctuation (e.g. "တွင် ပါဝင်သူများ" or "ကျပ် (၄၅)သိန်း")
                    // ONLY if another Myanmar character follows before any breaker or cap!
                    int peek = i;
                    int neutralCount = 0;
                    bool foundNextMyanmar = false;
                    while (peek < n &&
                           neutralCount < MaxBridgeNeutralChars &&
                           (peek - spanStart) < MaxCoalescedSpanLength)
                    {
                        char pc = s[peek];
                        if (IsMyanmarScriptCodePoint(pc))
                        {
                            foundNextMyanmar = true;
                            break;
                        }
                        if (IsLatinLetter(pc) || pc < ' ' || pc == '^')
                            break;

                        peek++;
                        neutralCount++;
                    }

                    if (foundNextMyanmar)
                    {
                        i = peek + 1;
                        lastMyanmarEnd = i;
                    }
                    else
                    {
                        break;
                    }
                }

                // Never slice in the middle of a Myanmar syllable cluster (e.g., splitting 'ငွေ' into 'ငွ' + 'ေ')
                // when MaxCoalescedSpanLength is reached — finish the current cluster cleanly so Word COM Range/Find matches 100%!
                int tailGuard = 0;
                while (i < n &&
                       tailGuard < MaxClusterCompletionTail &&
                       IsMyanmarScriptCodePoint(s[i]) &&
                       IsMyanmarClusterContinuation(s, i))
                {
                    i++;
                    lastMyanmarEnd = i;
                    tailGuard++;
                }

                int len = lastMyanmarEnd - spanStart;
                if (len > 0)
                {
                    spans.Add(new MyanmarTextSpan(spanStart, len, s.Substring(spanStart, len)));
                }
                i = Math.Max(i, lastMyanmarEnd);
            }

            return spans;
        }
    }
}
