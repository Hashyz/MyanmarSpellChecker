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

        /// <summary>
        /// Extracts inline mixed-script tokens where Latin/parenthesized text is directly glued with zero whitespace
        /// to Myanmar characters (e.g. <c>ကြိုတင်မှာဝယ်မှု(Presales)တွင်</c>, <c>ကြိုတင်မှာဝယ်မှု(Presales)</c>,
        /// <c>(EV)ကုမ္ပဏီများက</c>, or <c>ကြိုတင်မှာဝယ်မှု(Pre Sales)တွင်</c>).
        /// Setting <c>NoProofing = 1</c> on these glued compounds prevents Word's built-in As-You-Type spell/spacing
        /// engine from painting false red squiggles on the Burmese suffix right after <c>)</c>, while leaving all
        /// whitespace-separated English words (<c>SHWE Bank</c>, <c>Departmental Store(DS)</c>, <c>Tiktok</c>,
        /// <c>(Ultimate Star)</c>) untouched at <c>NoProofing = 0</c>.
        /// </summary>
        public static List<MyanmarTextSpan> ExtractGluedMixedScriptTokens(string? text)
        {
            var glued = new List<MyanmarTextSpan>(4);
            if (string.IsNullOrEmpty(text))
                return glued;

            string s = text!;
            int n = s.Length;
            int i = 0;

            while (i < n)
            {
                char c0 = s[i];
                if (c0 <= ' ' || char.IsWhiteSpace(c0) || c0 == '^')
                {
                    i++;
                    continue;
                }

                int regionStart = i;
                while (i < n)
                {
                    char c = s[i];
                    if (c <= ' ' || char.IsWhiteSpace(c) || c == '^')
                        break;

                    // Bridge internal single spaces inside a short balanced (...) or [...] group ONLY if that bracketed group
                    // is directly glued (zero whitespace) to a Myanmar character on its left or right!
                    if (c == '(' || c == '[')
                    {
                        char closeCh = c == '(' ? ')' : ']';
                        bool gluedLeft = i > 0 && IsMyanmarScriptCodePoint(s[i - 1]);
                        int closeIdx = FindBalancedShortBracketClose(s, i, closeCh, maxGroupLength: 48);
                        if (closeIdx > i)
                        {
                            bool gluedRight = (closeIdx + 1 < n) && IsMyanmarScriptCodePoint(s[closeIdx + 1]);
                            if (gluedLeft || gluedRight)
                            {
                                i = closeIdx + 1;
                                continue;
                            }
                        }
                    }

                    i++;
                }

                int regionEnd = i;
                bool hasMyanmar = false;
                bool hasLatin = false;
                for (int k = regionStart; k < regionEnd; k++)
                {
                    char kc = s[k];
                    if (IsMyanmarScriptCodePoint(kc))
                        hasMyanmar = true;
                    else if (IsLatinLetter(kc))
                        hasLatin = true;

                    if (hasMyanmar && hasLatin)
                        break;
                }

                if (!hasMyanmar || !hasLatin)
                    continue;

                int regionLen = regionEnd - regionStart;
                if (regionLen <= MaxCoalescedSpanLength)
                {
                    glued.Add(new MyanmarTextSpan(regionStart, regionLen, s.Substring(regionStart, regionLen)));
                    continue;
                }

                // Ultra-long unspaced Burmese clause containing inline glued Latin/parenthesized islands:
                // emit cluster-safe <= 160-char windows centered around each Latin/bracket island.
                int pos = regionStart;
                while (pos < regionEnd)
                {
                    if (!IsLatinLetter(s[pos]))
                    {
                        pos++;
                        continue;
                    }

                    int islandStart = pos;
                    while (islandStart > regionStart &&
                           (s[islandStart - 1] == '(' || s[islandStart - 1] == '[' || char.IsDigit(s[islandStart - 1])))
                    {
                        islandStart--;
                    }

                    int islandEnd = pos + 1;
                    while (islandEnd < regionEnd && !IsMyanmarScriptCodePoint(s[islandEnd]))
                    {
                        islandEnd++;
                    }

                    int winStart = Math.Max(regionStart, islandStart - 20);
                    while (winStart > regionStart && IsMyanmarClusterContinuation(s, winStart))
                        winStart--;

                    int winEnd = Math.Min(regionEnd, Math.Min(winStart + MaxCoalescedSpanLength, islandEnd + 20));
                    while (winEnd < regionEnd &&
                           (winEnd - winStart) < (MaxCoalescedSpanLength + MaxClusterCompletionTail) &&
                           IsMyanmarClusterContinuation(s, winEnd))
                    {
                        winEnd++;
                    }

                    if (winEnd > winStart)
                    {
                        glued.Add(new MyanmarTextSpan(winStart, winEnd - winStart, s.Substring(winStart, winEnd - winStart)));
                    }

                    pos = Math.Max(islandEnd, winEnd);
                }
            }

            return glued;
        }

        private static int FindBalancedShortBracketClose(string s, int openIdx, char closeCh, int maxGroupLength)
        {
            int limit = Math.Min(s.Length, openIdx + maxGroupLength);
            for (int k = openIdx + 1; k < limit; k++)
            {
                char kc = s[k];
                if (kc < ' ' || kc == '\t' || kc == '\r' || kc == '\n' || kc == '\a' || kc == '^')
                    return -1;
                if (kc == closeCh)
                    return k;
            }
            return -1;
        }
    }
}
