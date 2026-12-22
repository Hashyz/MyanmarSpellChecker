using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using MyanmarSpellChecker.Core.Localization;
using MyanmarSpellChecker.Core.Models;
using MyanmarSpellChecker.Core.Nlp;
using MyanmarSpellChecker.Core.Typography;
using Word = Microsoft.Office.Interop.Word;

namespace MyanmarSpellChecker.WordAddIn.Interop
{
    public sealed class DocumentProofingItem
    {
        public string StoryName { get; set; } = UiLocalizer.Pick("Body", "စာကိုယ် (Body)");
        public Word.WdStoryType StoryType { get; set; } = Word.WdStoryType.wdMainTextStory;
        /// <summary>
        /// Unique per-document story/shape container slot (0 = Main Body Story, 1 = Footnotes, 2 = Endnotes, >= 3 = Header/Footer/Shape container).
        /// Prevents StartOffset == 0 in Footnotes, Headers, or TextBox Shapes from colliding with Main Body offsets.
        /// </summary>
        public int StorySlotId { get; set; }
        public Word.Range? StoryContainerRange { get; set; }
        public int ParagraphIndex { get; set; }
        public string ParagraphSnippet { get; set; } = string.Empty;

        /// <summary>
        /// Live Word.Range COM object that automatically shifts when earlier text in the document is edited.
        /// May be resolved lazily on demand for issues beyond <see cref="SafeUnderlineManager.MaxLiveWavyUnderlinesPerDocument"/>
        /// on massive 100+ page books so Word never pins thousands of COM RCWs.
        /// </summary>
        public Word.Range? TargetRange { get; set; }

        /// <summary>
        /// Managed cached bounds updated on bind and cursor near-hits so arrow-key navigation avoids O(N) live COM calls.
        /// </summary>
        public int CachedStart { get; set; }
        public int CachedEnd { get; set; }

        public int FallbackStartOffset { get; set; }
        public int FallbackParagraphStart { get; set; } = -1;
        public int FallbackParagraphEnd { get; set; } = -1;
        public Word.WdUnderline OriginalUnderline { get; set; } = Word.WdUnderline.wdUnderlineNone;
        public Word.WdColor OriginalUnderlineColor { get; set; } = Word.WdColor.wdColorAutomatic;
        public ProofingIssue Issue { get; set; } = new ProofingIssue();
        public bool IsResolved { get; set; }

        // Lazily resolved friendly layout coordinates (Page #, Line # inside paragraph, Table Row/Col)
        public bool HasResolvedFriendlyLocation { get; set; }
        public int PageNumber { get; set; }
        public int LineInParagraph { get; set; }
        public int TableRowIndex { get; set; }
        public int TableColumnIndex { get; set; }

        public string FormatPageLabel()
        {
            int p = PageNumber > 0 ? PageNumber : 1;
            return UiLocalizer.Pick($"Page {p}", $"စာမျက်နှာ {p}");
        }

        public string FormatSectionAndParagraphLabel()
        {
            int para = ParagraphIndex > 0 ? ParagraphIndex : 1;
            if (TableRowIndex > 0 && TableColumnIndex > 0)
            {
                return UiLocalizer.Pick(
                    $"Table (R{TableRowIndex}, C{TableColumnIndex}) • Para {para}",
                    $"ဇယား (တန်း {TableRowIndex}၊ ကော်လံ {TableColumnIndex}) • ပိုဒ် {para}");
            }

            string story = (StoryName ?? string.Empty).Trim();
            bool isMainBody = string.IsNullOrEmpty(story) ||
                              story.Equals("Body", StringComparison.OrdinalIgnoreCase) ||
                              story.IndexOf("စာကိုယ်", StringComparison.Ordinal) >= 0;
            if (isMainBody)
            {
                return UiLocalizer.Pick($"Paragraph {para}", $"စာပိုဒ် {para}");
            }

            return UiLocalizer.Pick($"{story} • Para {para}", $"{story} • ပိုဒ် {para}");
        }

        public string FormatLineLabel()
        {
            int ln = LineInParagraph > 0
                ? LineInParagraph
                : Math.Max(1, ((Issue?.StartIndex ?? 0) / 62) + 1);
            return UiLocalizer.Pick($"Line {ln}", $"လိုင်း {ln}");
        }

        public string FormatFriendlyLocation()
        {
            return $"{FormatPageLabel()} • {FormatSectionAndParagraphLabel()}, {FormatLineLabel()}";
        }
    }

    /// <summary>
    /// Manages Red (Spelling/Lookalike/Zawgyi) and Blue (Grammar/ရုံးသုံးမြန်မာစာ) wavy underlines
    /// using live Word.Range objects. Snapshots & restores original user underlines (e.g. wdUnderlineSingle on 'အကြောင်းအရာ ။')
    /// and automatically strips/restores wavy underlines across Save & Print events.
    /// </summary>
    public sealed class SafeUnderlineManager : IDisposable
    {
        public const int MaxLiveWavyUnderlinesPerDocument = 450;
        public const Word.WdColor WdColorYellowReviewNeeded = (Word.WdColor)0x0000B4F0; // Crisp Golden Yellow (#F0B400 in BGR)
        public const Word.WdColor WdColorPurpleZeroWidth = (Word.WdColor)0x00ED3A7C;    // Royal Violet/Purple (#7C3AED in BGR)

        public static Word.WdColor GetUnderlineColorForIssue(ProofingIssue issue)
        {
            if (issue == null)
                return WdColorYellowReviewNeeded;
            if (issue.IsHiddenZeroWidth)
                return WdColorPurpleZeroWidth;
            if (issue.IsReviewNeeded)
                return WdColorYellowReviewNeeded;
            if (issue.IsGrammarOrStyle)
                return Word.WdColor.wdColorBlue;
            return Word.WdColor.wdColorRed;
        }

        /// <summary>
        /// Lazily populates exact Page #, Table (Row, Col), and visual Line # inside the paragraph
        /// on demand when opening Review &amp; Fix or exporting an Audit Report — caching paragraph start
        /// lookups so background live scanning stays 100% zero-overhead.
        /// </summary>
        public void EnsureFriendlyLocationsResolved(
            Word.Document? doc,
            IEnumerable<DocumentProofingItem>? items,
            int maxComQueries = 260)
        {
            if (items == null)
                return;

            var paraStartInfoCache = new Dictionary<(int Slot, int ParaStart), (int Page, int FirstLine)>();
            int comQueriesUsed = 0;

            foreach (var item in items)
            {
                if (item == null || item.HasResolvedFriendlyLocation)
                    continue;

                int fallbackLine = Math.Max(1, ((item.Issue?.StartIndex ?? 0) / 62) + 1);
                item.LineInParagraph = fallbackLine;
                item.PageNumber = Math.Max(1, item.PageNumber);

                if (doc == null || comQueriesUsed >= maxComQueries)
                {
                    item.HasResolvedFriendlyLocation = true;
                    continue;
                }

                try
                {
                    Word.Range? r = item.TargetRange;
                    if (r == null && item.StorySlotId == 0 && item.FallbackStartOffset >= 0)
                    {
                        r = doc.Range(item.FallbackStartOffset, item.FallbackStartOffset + Math.Max(1, item.Issue?.Length ?? 1));
                    }

                    if (r != null)
                    {
                        comQueriesUsed++;
                        int issuePage = 1;
                        int issuePageLine = -1;
                        try
                        {
                            object pObj = r.get_Information(Word.WdInformation.wdActiveEndAdjustedPageNumber);
                            if (pObj is int pi && pi > 0) issuePage = pi;
                        }
                        catch { }

                        try
                        {
                            object lObj = r.get_Information(Word.WdInformation.wdFirstCharacterLineNumber);
                            if (lObj is int li && li > 0) issuePageLine = li;
                        }
                        catch { }

                        try
                        {
                            object inTblObj = r.get_Information(Word.WdInformation.wdWithInTable);
                            if (inTblObj is bool inTbl && inTbl && r.Cells != null && r.Cells.Count > 0)
                            {
                                Word.Cell c1 = r.Cells[1];
                                item.TableRowIndex = c1.RowIndex;
                                item.TableColumnIndex = c1.ColumnIndex;
                            }
                        }
                        catch { }

                        item.PageNumber = issuePage;

                        if (issuePageLine > 0)
                        {
                            int paraPage = issuePage;
                            int paraFirstLine = -1;
                            var pKey = (item.StorySlotId, item.FallbackParagraphStart);

                            if (item.FallbackParagraphStart >= 0 && paraStartInfoCache.TryGetValue(pKey, out var cachedPara))
                            {
                                paraPage = cachedPara.Page;
                                paraFirstLine = cachedPara.FirstLine;
                            }
                            else
                            {
                                try
                                {
                                    Word.Range? pStartRange = null;
                                    if (item.StorySlotId == 0 && item.FallbackParagraphStart >= 0)
                                    {
                                        pStartRange = doc.Range(item.FallbackParagraphStart, item.FallbackParagraphStart);
                                    }
                                    else if (r.Paragraphs != null && r.Paragraphs.Count > 0)
                                    {
                                        Word.Range pr = r.Paragraphs[1].Range;
                                        pStartRange = pr.Duplicate;
                                        pStartRange.Collapse(Word.WdCollapseDirection.wdCollapseStart);
                                    }

                                    if (pStartRange != null)
                                    {
                                        comQueriesUsed++;
                                        object ppObj = pStartRange.get_Information(Word.WdInformation.wdActiveEndAdjustedPageNumber);
                                        object plObj = pStartRange.get_Information(Word.WdInformation.wdFirstCharacterLineNumber);
                                        if (ppObj is int ppi && ppi > 0) paraPage = ppi;
                                        if (plObj is int pli && pli > 0) paraFirstLine = pli;
                                        if (item.FallbackParagraphStart >= 0)
                                            paraStartInfoCache[pKey] = (paraPage, paraFirstLine);
                                    }
                                }
                                catch { }
                            }

                            if (paraFirstLine > 0 && issuePage == paraPage && issuePageLine >= paraFirstLine)
                            {
                                item.LineInParagraph = (issuePageLine - paraFirstLine) + 1;
                            }
                            else if (issuePage > paraPage)
                            {
                                // Paragraph spans a page break: combine estimated prior-page lines with current page line
                                item.LineInParagraph = Math.Max(issuePageLine, fallbackLine);
                            }
                        }
                    }
                }
                catch { }

                item.HasResolvedFriendlyLocation = true;
            }
        }

        private sealed class TrackedRangeState
        {
            public Word.Document Document { get; set; } = null!;
            public Word.Range Range { get; set; } = null!;
            public int StorySlotId { get; set; }
            public int CachedStart { get; set; }
            public int CachedEnd { get; set; }
            public Word.WdUnderline OriginalUnderline { get; set; }
            public Word.WdColor OriginalUnderlineColor { get; set; }
            public Word.WdColor AppliedUnderlineColor { get; set; }
        }

        private sealed class DocumentIdentityComparer : IEqualityComparer<Word.Document>
        {
            public static readonly DocumentIdentityComparer Instance = new DocumentIdentityComparer();
            public bool Equals(Word.Document? x, Word.Document? y) => ReferenceEquals(x, y);
            public int GetHashCode(Word.Document obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool IsWindowEnabled(IntPtr hWnd);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr GetActiveWindow();

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);

        private readonly Word.Application _app;

        public event Action<Word.Document, DocumentProofingItem, string>? IssueReplacedInDocument;
        private readonly List<TrackedRangeState> _trackedRanges = new List<TrackedRangeState>();
        private readonly HashSet<Word.Document> _documentsWithAppliedWavy =
            new HashSet<Word.Document>(DocumentIdentityComparer.Instance);
        private readonly HashSet<Word.Document> _bakedWavyHealedDocuments =
            new HashSet<Word.Document>(DocumentIdentityComparer.Instance);
        private readonly Dictionary<Word.Document, HashSet<long>> _noProofAppliedSpans =
            new Dictionary<Word.Document, HashSet<long>>(DocumentIdentityComparer.Instance);
        private readonly Timer _postSaveRestoreTimer;
        private Word.Document? _pendingRestoreDoc;
        private bool _pendingRestoreIsModalOrBackstage;
        private string _pendingPreSaveFullName = string.Empty;
        private DateTime _pendingStripStartedUtc = DateTime.MinValue;
        private DateTime _pendingModalClosedSeenUtc = DateTime.MinValue;
        private int _pendingDeferralTicks;

        /// <summary>
        /// Session-safe visual underline visibility switch (defaults to <c>true</c> every time Word launches).
        /// When <c>false</c>, Proofing cards, click-to-jump, Quick-Fix, and Review &amp; Fix remain 100% active
        /// while zero <c>wdUnderlineWavy</c> marks are drawn on the document canvas.
        /// </summary>
        public bool IsVisualUnderlineEnabled { get; set; } = true;

        public static bool IsAnyWavyUnderlineStyle(Word.WdUnderline u) =>
            u == Word.WdUnderline.wdUnderlineWavy ||
            u == Word.WdUnderline.wdUnderlineWavyHeavy ||
            u == Word.WdUnderline.wdUnderlineWavyDouble;

        public SafeUnderlineManager(Word.Application app)
        {
            _app = app ?? throw new ArgumentNullException(nameof(app));
            _postSaveRestoreTimer = new Timer { Interval = 550 };
            _postSaveRestoreTimer.Tick += OnPostSaveRestoreTimerTick;
        }

        /// <summary>
        /// O(1) pure-managed check returning whether this add-in has ever applied a wavy underline to <paramref name="doc"/>.
        /// Immune to user single/double underlines or hyperlinks that cause <c>doc.Content.Font.Underline</c> to return <c>wdUndefined (9999999)</c>.
        /// </summary>
        public bool HasEverAppliedWavyUnderlines(Word.Document? doc) =>
            doc != null && _documentsWithAppliedWavy.Contains(doc);

        public bool HasTrackedInSpanForDocument(Word.Document? doc, int startOffset, int endOffset, int storySlotId = 0)
        {
            if (doc == null || _trackedRanges.Count == 0)
                return false;
            return HasTrackedInSpan(doc, startOffset, endOffset, storySlotId);
        }

        public bool HasNoProofSpanApplied(Word.Document doc, int storySlotId, int startOffset, int endOffset)
        {
            long key = (((long)(storySlotId & 0xFFFF)) << 48) |
                       (((long)((uint)startOffset & 0xFFFFFF)) << 24) |
                       ((uint)endOffset & 0xFFFFFF);
            return _noProofAppliedSpans.TryGetValue(doc, out var set) && set.Contains(key);
        }

        public void ResetNoProofCacheForDocument(Word.Document? doc)
        {
            if (doc != null)
            {
                _noProofAppliedSpans.Remove(doc);
            }
        }

        public void RefreshScreenAfterNoProofUpdate(Word.Document? doc = null)
        {
            if (doc != null)
            {
                try
                {
                    bool wasSaved = doc.Saved;
                    if (doc.ShowSpellingErrors)
                    {
                        // Flush Word's cached As-You-Type visual red squiggle display list (e.g. on glued '(Presales)တွင်')
                        doc.ShowSpellingErrors = false;
                        doc.ShowSpellingErrors = true;
                        if (wasSaved)
                        {
                            doc.Saved = true;
                        }
                    }
                }
                catch
                {
                    // Ignore protected/read-only document states
                }
            }

            try
            {
                _app.ScreenRefresh();
            }
            catch
            {
                // Ignore transient COM busy states
            }
        }

        /// <summary>
        /// Directly inspects Word's live <c>SpellingErrors</c> and <c>GrammaticalErrors</c> collections and sets
        /// <c>NoProofing = 1</c> on any token containing Myanmar characters (including glued Latin+Myanmar tokens
        /// like <c>(Presales)တွင်</c> or <c>(EV)ကုမ္ပဏီများက</c>), while leaving pure-English errors untouched at <c>NoProofing = 0</c>.
        /// </summary>
        public bool SilenceBuiltInWordProofingErrorsOnMyanmarTokens(Word.Document? doc)
        {
            if (doc == null)
                return false;

            bool anySilenced = false;
            try
            {
                if (SilenceMyanmarProofreadingErrorCollection(doc.SpellingErrors))
                    anySilenced = true;
            }
            catch { }

            try
            {
                if (SilenceMyanmarProofreadingErrorCollection(doc.GrammaticalErrors))
                    anySilenced = true;
            }
            catch { }

            return anySilenced;
        }

        private static bool SilenceMyanmarProofreadingErrorCollection(Word.ProofreadingErrors? errs)
        {
            if (errs == null)
                return false;

            bool silenced = false;
            int count = errs.Count;
            int cap = Math.Min(count, 400);
            for (int i = cap; i >= 1; i--)
            {
                try
                {
                    Word.Range errRange = errs[i];
                    string txt = errRange.Text ?? string.Empty;
                    if (ContainsMyanmarCharacters(txt))
                    {
                        errRange.NoProofing = 1;
                        silenced = true;
                    }
                }
                catch { }
            }
            return silenced;
        }

        public bool SuppressBuiltInEnglishSquigglesOnRangeOnce(
            Word.Document doc,
            Word.Range? range,
            int storySlotId,
            int startOffset,
            int endOffset)
        {
            if (doc == null || range == null)
                return false;
            if (!TryMarkNoProofSpanApplied(doc, storySlotId, startOffset, endOffset))
                return false;

            try
            {
                int np = range.NoProofing;
                if (np == 0 || np == 9999999)
                {
                    range.NoProofing = 1;
                    return true;
                }
            }
            catch
            {
                // Ignore read-only or protected document sections
            }
            return false;
        }

        /// <summary>
        /// Suppresses Word's built-in US-English red spellcheck squiggles on ALL Myanmar words in <paramref name="containerRange"/>
        /// (both pure-Myanmar paragraphs AND mixed Myanmar + English paragraphs like "4. Campaign တွင် ပါဝင်သူများ ... Tiktok ..."),
        /// while leaving English words at <c>NoProofing = 0</c> and 100% preserving user <c>wdUnderlineSingle</c> formatting.
        /// </summary>
        public bool SuppressBuiltInEnglishSquigglesOnMyanmarText(
            Word.Document doc,
            Word.Range? containerRange,
            string? cleanedContainerText,
            int storySlotId,
            int startOffset,
            int endOffset)
        {
            if (doc == null || containerRange == null || string.IsNullOrEmpty(cleanedContainerText))
                return false;

            MyanmarProofingSpanExtractor.ClassifyMyanmarAndLatinPresence(
                cleanedContainerText,
                out bool hasMyanmar,
                out bool hasLatin);

            if (!hasMyanmar)
                return false;

            if (!TryMarkNoProofSpanApplied(doc, storySlotId, startOffset, endOffset))
                return false;

            bool anyMutated = false;
            try
            {
                if (!hasLatin)
                {
                    int np = containerRange.NoProofing;
                    if (np == 0 || np == 9999999)
                    {
                        containerRange.NoProofing = 1;
                        anyMutated = true;
                    }
                    return anyMutated;
                }

                // Mixed Myanmar + English paragraph:
                // 1. Set NoProofing = 1 strictly on coalesced Myanmar script spans so standalone English words
                //    (e.g. "SHWE Bank", "Tiktok", "Thumainbayan", "Licencing") keep native English spellchecking!
                var spans = MyanmarProofingSpanExtractor.ExtractNonLatinMyanmarSpans(cleanedContainerText);
                List<VisibleCharSpan>? lazyCharMap = null;
                for (int i = 0; i < spans.Count; i++)
                {
                    var sp = spans[i];
                    try
                    {
                        Word.Range? subRange = ResolveIssueRange(
                            containerRange,
                            cleanedContainerText!,
                            sp.Start,
                            sp.Length,
                            sp.Text,
                            ref lazyCharMap);

                        if (subRange != null)
                        {
                            int np = subRange.NoProofing;
                            if (np == 0 || np == 9999999)
                            {
                                subRange.NoProofing = 1;
                                anyMutated = true;
                            }
                        }
                    }
                    catch
                    {
                        // Continue remaining spans if a sub-range is inside a locked content control
                    }
                }

                // 2. Also shield inline glued mixed-script tokens where Latin/parenthesized text is attached with zero whitespace
                //    directly to Myanmar script (e.g. "ကြိုတင်မှာဝယ်မှု(Presales)တွင်" or "(EV)ကုမ္ပဏီများက"), preventing Word's
                //    built-in As-You-Type spell/spacing engine from drawing a false red squiggle on the Burmese suffix after ')'.
                var gluedTokens = MyanmarProofingSpanExtractor.ExtractGluedMixedScriptTokens(cleanedContainerText);
                for (int i = 0; i < gluedTokens.Count; i++)
                {
                    var gt = gluedTokens[i];
                    try
                    {
                        Word.Range? gluedRange = ResolveIssueRange(
                            containerRange,
                            cleanedContainerText!,
                            gt.Start,
                            gt.Length,
                            gt.Text,
                            ref lazyCharMap);

                        if (gluedRange != null)
                        {
                            int np = gluedRange.NoProofing;
                            if (np == 0 || np == 9999999)
                            {
                                gluedRange.NoProofing = 1;
                                anyMutated = true;
                            }
                        }
                    }
                    catch
                    {
                        // Continue remaining glued tokens if inside a locked content control
                    }
                }
            }
            catch
            {
                // Ignore read-only or protected document sections
            }

            return anyMutated;
        }

        private bool TryMarkNoProofSpanApplied(Word.Document doc, int storySlotId, int startOffset, int endOffset)
        {
            long key = (((long)(storySlotId & 0xFFFF)) << 48) |
                       (((long)((uint)startOffset & 0xFFFFFF)) << 24) |
                       ((uint)endOffset & 0xFFFFFF);
            if (!_noProofAppliedSpans.TryGetValue(doc, out var set))
            {
                set = new HashSet<long>();
                _noProofAppliedSpans[doc] = set;
            }
            return set.Add(key);
        }

        public int GetTrackedCountForDocument(Word.Document doc)
        {
            if (doc == null || _trackedRanges.Count == 0)
                return 0;

            int count = 0;
            for (int i = 0; i < _trackedRanges.Count; i++)
            {
                if (ReferenceEquals(_trackedRanges[i].Document, doc))
                    count++;
            }
            return count;
        }

        /// <summary>
        /// Zero-COM-allocation builder for issues beyond <see cref="MaxLiveWavyUnderlinesPerDocument"/> on massive documents.
        /// Keeps all issues 100% clickable, previewable, and batch-fixable without pinning thousands of live Word.Range RCWs.
        /// </summary>
        public static List<DocumentProofingItem> CreateUnboundProofingItems(
            string storyName,
            Word.WdStoryType storyType,
            int paragraphIndex,
            int paragraphStartOffset,
            int paragraphEndOffset,
            string cleanedParagraphText,
            IReadOnlyList<ProofingIssue> issues,
            int storySlotId = 0,
            Word.Range? storyContainerRange = null)
        {
            var list = new List<DocumentProofingItem>(issues.Count);
            string snippet = BuildTrimmedSnippet(cleanedParagraphText);
            for (int i = 0; i < issues.Count; i++)
            {
                var issue = issues[i];
                int estStart = paragraphStartOffset + Math.Max(0, issue.StartIndex);
                int estEnd = estStart + Math.Max(1, issue.Length);
                list.Add(new DocumentProofingItem
                {
                    StoryName = storyName,
                    StoryType = storyType,
                    StorySlotId = storySlotId,
                    StoryContainerRange = storyContainerRange,
                    ParagraphIndex = paragraphIndex,
                    ParagraphSnippet = snippet,
                    TargetRange = null,
                    CachedStart = estStart,
                    CachedEnd = estEnd,
                    FallbackStartOffset = estStart,
                    FallbackParagraphStart = paragraphStartOffset,
                    FallbackParagraphEnd = paragraphEndOffset,
                    OriginalUnderline = Word.WdUnderline.wdUnderlineNone,
                    OriginalUnderlineColor = Word.WdColor.wdColorAutomatic,
                    Issue = issue
                });
            }
            return list;
        }

        private static string BuildTrimmedSnippet(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return string.Empty;

            string trimmed = text!.Trim();
            return trimmed.Length <= 240
                ? trimmed
                : MyanmarSpellChecker.Core.Nlp.MyanmarSyllableBreaker.TruncateAtSyllableBoundary(trimmed, 240, "…");
        }

        /// <summary>
        /// Binds issues in a story/paragraph range to live Word.Range objects, snapshots their original user underline
        /// formatting (such as wdUnderlineSingle on 'အကြောင်းအရာ ။'), and applies Red or Blue wavy underlines.
        /// Must run on the Word STA thread.
        /// </summary>
        public List<DocumentProofingItem> BindAndUnderlineRangeIssues(
            Word.Document doc,
            Word.Range containerRange,
            string storyName,
            int paragraphIndex,
            IReadOnlyList<ProofingIssue> issues,
            bool insideSharedBatch = false,
            bool applyVisualUnderline = true,
            string? preloadedCleanText = null,
            Word.WdStoryType storyType = Word.WdStoryType.wdMainTextStory,
            bool? knownDocHasNoUnderlines = null,
            int maxLiveUnderlines = MaxLiveWavyUnderlinesPerDocument,
            bool allowResidualWavyScrub = true,
            int storySlotId = 0,
            Word.Range? storyContainerRange = null)
        {
            var boundItems = new List<DocumentProofingItem>(issues.Count);
            if (doc == null || containerRange == null)
                return boundItems;

            bool wasSaved = !insideSharedBatch && doc.Saved;
            int containerStart = containerRange.Start;
            int containerEnd = containerRange.End;
            string cleanedContainerText = preloadedCleanText ?? CleanWordControlChars(containerRange.Text ?? string.Empty);
            string snippet = issues.Count > 0 ? BuildTrimmedSnippet(cleanedContainerText) : string.Empty;
            bool hasMyanmar = ContainsMyanmarCharacters(cleanedContainerText);
            bool needsNoProofSync = hasMyanmar && !HasNoProofSpanApplied(doc, storySlotId, containerStart, containerEnd);
            bool docNeverHadAddInWavy = (knownDocHasNoUnderlines == true) || !HasEverAppliedWavyUnderlines(doc);
            bool hasExistingTracked = !docNeverHadAddInWavy && HasTrackedInSpan(doc, containerStart, containerEnd, storySlotId);
            bool hasPotentialWavy = false;
            if (allowResidualWavyScrub)
            {
                try
                {
                    Word.WdUnderline cu = containerRange.Font.Underline;
                    hasPotentialWavy = IsAnyWavyUnderlineStyle(cu) || (int)cu == 9999999;
                }
                catch { }
            }

            bool effectiveApplyVisual = applyVisualUnderline && IsVisualUnderlineEnabled;

            // Fast no-op path: nothing to strip, no stray wavy underline, no unshielded Myanmar text, and no issues -> touch ZERO COM properties!
            if (issues.Count == 0 && !hasExistingTracked && !hasPotentialWavy && !needsNoProofSync)
            {
                return boundItems;
            }

            Word.UndoRecord? undoRecord = null;
            bool startedOwnUndo = false;

            try
            {
                if (!insideSharedBatch)
                {
                    startedOwnUndo = TryBeginOwnUndoRecord(
                        UiLocalizer.Pick("Myanmar Spell Check", "မြန်မာစာ စာလုံးပေါင်းစစ်ဆေးခြင်း"),
                        out undoRecord);
                }

                // Suppress Word's built-in English red squiggles on ALL Myanmar runs (both clean & flagged, pure & mixed English+Myanmar)
                // while keeping English words at NoProofing = 0!
                if (needsNoProofSync)
                {
                    SuppressBuiltInEnglishSquigglesOnMyanmarText(
                        doc,
                        containerRange,
                        cleanedContainerText,
                        storySlotId,
                        containerStart,
                        containerEnd);
                }

                // 1. Restore & remove any previously tracked wavy underlines inside this container range
                if (hasExistingTracked)
                {
                    RestoreAndRemoveTrackedInSpan(doc, containerStart, containerEnd, storySlotId);
                }

                // 1b. Scrub any residual/inherited/baked wdUnderlineWavy (e.g. from Save As in an older build, pasting over wavy text,
                // or typing spaces/Enter right after a tracked wavy word — where Font.Underline returns 0 on whitespace!)
                // while 100% preserving user underlines such as wdUnderlineSingle on 'အကြောင်းအရာ ။' and hyperlinks
                if (hasPotentialWavy || (allowResidualWavyScrub && hasExistingTracked))
                {
                    ScrubResidualWavyUnderlines(containerRange);
                }

                if (!effectiveApplyVisual && issues.Count > 0)
                {
                    return CreateUnboundProofingItems(
                        storyName,
                        storyType,
                        paragraphIndex,
                        containerStart,
                        containerEnd,
                        cleanedContainerText,
                        issues,
                        storySlotId,
                        storyContainerRange);
                }

                int currentDocTracked = GetTrackedCountForDocument(doc);

                int effectiveUnderlineCap = Math.Max(10, maxLiveUnderlines);

                // 2. Bind each issue to an exact live Word.Range (immune to hidden HYPERLINK/citation field-code offset shifts!),
                //    snapshot original underline, and apply Red or Blue wavy underline.
                List<VisibleCharSpan>? lazyCharMap = null;
                foreach (var issue in issues)
                {
                    if (currentDocTracked >= effectiveUnderlineCap)
                    {
                        int estStart = containerStart + Math.Max(0, issue.StartIndex);
                        boundItems.Add(new DocumentProofingItem
                        {
                            StoryName = storyName,
                            StoryType = storyType,
                            StorySlotId = storySlotId,
                            StoryContainerRange = storyContainerRange,
                            ParagraphIndex = paragraphIndex,
                            ParagraphSnippet = snippet,
                            TargetRange = null,
                            CachedStart = estStart,
                            CachedEnd = estStart + Math.Max(1, issue.Length),
                            FallbackStartOffset = estStart,
                            FallbackParagraphStart = containerStart,
                            FallbackParagraphEnd = containerEnd,
                            OriginalUnderline = Word.WdUnderline.wdUnderlineNone,
                            OriginalUnderlineColor = Word.WdColor.wdColorAutomatic,
                            Issue = issue
                        });
                        continue;
                    }

                    try
                    {
                        Word.Range? issueRange = ResolveIssueRange(
                            containerRange,
                            cleanedContainerText,
                            issue.StartIndex,
                            issue.Length,
                            issue.OriginalText,
                            ref lazyCharMap);

                        if (issueRange == null)
                            continue;

                        int resolvedStart = issueRange.Start;
                        int resolvedEnd = issueRange.End;
                        Word.WdUnderline origUnderline = Word.WdUnderline.wdUnderlineNone;
                        Word.WdColor origColor = Word.WdColor.wdColorAutomatic;
                        try
                        {
                            origUnderline = issueRange.Font.Underline;
                            if (origUnderline != Word.WdUnderline.wdUnderlineNone &&
                                origUnderline != Word.WdUnderline.wdUnderlineWavy &&
                                (int)origUnderline != 9999999)
                            {
                                origColor = issueRange.Font.UnderlineColor;
                            }
                        }
                        catch { }

                        // Guard against undefined or previously applied wavy underline
                        if (origUnderline == Word.WdUnderline.wdUnderlineWavy ||
                            (int)origUnderline == 9999999)
                        {
                            origUnderline = Word.WdUnderline.wdUnderlineNone;
                            origColor = Word.WdColor.wdColorAutomatic;
                        }

                        Word.WdColor appliedColor = GetUnderlineColorForIssue(issue);
                        issueRange.Font.Underline = Word.WdUnderline.wdUnderlineWavy;
                        issueRange.Font.UnderlineColor = appliedColor;
                        _documentsWithAppliedWavy.Add(doc);

                        _trackedRanges.Add(new TrackedRangeState
                        {
                            Document = doc,
                            Range = issueRange,
                            StorySlotId = storySlotId,
                            CachedStart = resolvedStart,
                            CachedEnd = resolvedEnd,
                            OriginalUnderline = origUnderline,
                            OriginalUnderlineColor = origColor,
                            AppliedUnderlineColor = appliedColor
                        });
                        currentDocTracked++;

                        boundItems.Add(new DocumentProofingItem
                        {
                            StoryName = storyName,
                            StoryType = storyType,
                            StorySlotId = storySlotId,
                            StoryContainerRange = storyContainerRange,
                            ParagraphIndex = paragraphIndex,
                            ParagraphSnippet = snippet,
                            TargetRange = issueRange,
                            CachedStart = resolvedStart,
                            CachedEnd = resolvedEnd,
                            FallbackStartOffset = resolvedStart,
                            FallbackParagraphStart = containerStart,
                            FallbackParagraphEnd = containerEnd,
                            OriginalUnderline = origUnderline,
                            OriginalUnderlineColor = origColor,
                            Issue = issue
                        });
                    }
                    catch
                    {
                        // Never let a single locked/protected range abort underlining the remaining issues in the paragraph
                    }
                }

                // Prevent collapsed typing caret right at the end of a flagged word from inheriting wavy underline on subsequent keystrokes,
                // ONLY when the caret does NOT sit on/inside any newly bound issue span (otherwise Word's word-at-IP rule strips the last pasted word's wavy underline!).
                if (!insideSharedBatch)
                {
                    ClearCollapsedCaretInheritedWavyUnderline(doc);
                }
            }
            catch
            {
                // Ignore transient COM range boundary errors during rapid user edits
            }
            finally
            {
                if (!insideSharedBatch)
                {
                    EndOwnUndoAndPreserveSaved(undoRecord, startedOwnUndo, doc, wasSaved);
                }
            }

            return boundItems;
        }

        /// <summary>
        /// Prevents a collapsed typing caret right after a flagged word/space from inheriting <c>wdUnderlineWavy</c>
        /// onto subsequent typed words (such as 'ဖြင့်လည်းကောင်း၊ '), while keeping wavy underlines on active bound words intact.
        /// </summary>
        private void ClearCollapsedCaretInheritedWavyUnderline(Word.Document doc)
        {
            try
            {
                Word.Selection? sel = _app.Selection;
                if (sel != null && sel.Start == sel.End && IsAnyWavyUnderlineStyle(sel.Font.Underline))
                {
                    int selPos = sel.Start;
                    bool touchesTrackedIssue = false;
                    for (int ti = 0; ti < _trackedRanges.Count; ti++)
                    {
                        var tr = _trackedRanges[ti];
                        if (!ReferenceEquals(tr.Document, doc))
                            continue;
                        if (selPos >= tr.CachedStart && selPos <= tr.CachedEnd)
                        {
                            touchesTrackedIssue = true;
                            break;
                        }
                    }

                    if (!touchesTrackedIssue)
                    {
                        sel.Font.Underline = Word.WdUnderline.wdUnderlineNone;
                        sel.Font.UnderlineColor = Word.WdColor.wdColorAutomatic;
                    }
                }
            }
            catch { }
        }

        /// <summary>
        /// Executes an STA chunk of paragraph underline bindings inside a single shared UndoRecord slice,
        /// batching ScreenUpdating so newly applied wavy underlines repaint crisply and immediately while preserving Document.Saved state.
        /// </summary>
        public void ExecuteInSharedProofingBatch(Word.Document doc, Action batchAction)
        {
            if (doc == null || batchAction == null)
                return;

            bool wasSaved = false;
            try { wasSaved = doc.Saved; } catch { }

            bool prevScreenUpdating = true;
            bool toggledScreenUpdating = false;
            try
            {
                prevScreenUpdating = _app.ScreenUpdating;
                if (prevScreenUpdating)
                {
                    _app.ScreenUpdating = false;
                    toggledScreenUpdating = true;
                }
            }
            catch { }

            Word.UndoRecord? undoRecord = null;
            bool startedOwnUndo = false;
            try
            {
                startedOwnUndo = TryBeginOwnUndoRecord(
                    UiLocalizer.Pick("Myanmar Spell Check", "မြန်မာစာ စာလုံးပေါင်းစစ်ဆေးခြင်း"),
                    out undoRecord);
                batchAction();
                ClearCollapsedCaretInheritedWavyUnderline(doc);
            }
            catch
            {
                // Ignore transient COM errors during rapid user edits
            }
            finally
            {
                EndOwnUndoAndPreserveSaved(undoRecord, startedOwnUndo, doc, wasSaved);
                if (toggledScreenUpdating)
                {
                    try { _app.ScreenUpdating = prevScreenUpdating; } catch { }
                }
            }
        }

        /// <summary>
        /// Releases all tracked COM Range references associated with a closing or closed document.
        /// </summary>
        public void PurgeClosedDocument(Word.Document? doc)
        {
            if (doc != null)
            {
                _documentsWithAppliedWavy.Remove(doc);
                _bakedWavyHealedDocuments.Remove(doc);
                _noProofAppliedSpans.Remove(doc);
                if (ReferenceEquals(_pendingRestoreDoc, doc))
                {
                    ClearPendingSaveOrPrintRestoreState();
                }
            }

            for (int i = _trackedRanges.Count - 1; i >= 0; i--)
            {
                var tracked = _trackedRanges[i];
                if (doc != null && ReferenceEquals(tracked.Document, doc))
                {
                    _trackedRanges.RemoveAt(i);
                    continue;
                }

                // Also prune any orphaned range whose underlying COM document has already disconnected
                try
                {
                    _ = tracked.Range.Start;
                }
                catch
                {
                    _trackedRanges.RemoveAt(i);
                }
            }
        }

        /// <summary>
        /// Lazily resolves a <see cref="Word.Range"/> for an unbound issue (beyond <see cref="MaxLiveWavyUnderlinesPerDocument"/>)
        /// on demand when the user clicks to jump to it or approves it for replacement.
        /// </summary>
        public Word.Range? EnsureTargetRangeResolved(Word.Document? doc, DocumentProofingItem? item)
        {
            if (item == null)
                return null;
            if (item.TargetRange != null)
                return item.TargetRange;

            Word.Document? targetDoc = doc;
            if (targetDoc == null)
            {
                try { targetDoc = _app.ActiveDocument; } catch { }
            }
            if (targetDoc == null)
                return null;

            try
            {
                Word.Range? storyRange = item.StoryContainerRange;
                if (storyRange == null)
                {
                    try { storyRange = targetDoc.StoryRanges[item.StoryType]; } catch { }
                    storyRange ??= targetDoc.Content;
                }
                if (storyRange == null)
                    return null;

                int storyStart = storyRange.Start;
                int storyEnd = storyRange.End;
                string expected = item.Issue.OriginalText ?? string.Empty;
                if (string.IsNullOrEmpty(expected) || storyEnd <= storyStart)
                    return null;

                // 1. Direct offset fast-path
                int directStart = item.FallbackStartOffset;
                int directEnd = directStart + item.Issue.Length;
                if (directStart >= storyStart && directEnd <= storyEnd)
                {
                    Word.Range probe = storyRange.Duplicate;
                    probe.SetRange(directStart, directEnd);
                    if (string.Equals(CleanWordControlChars(probe.Text ?? string.Empty), CleanWordControlChars(expected), StringComparison.Ordinal))
                    {
                        item.TargetRange = probe;
                        item.CachedStart = directStart;
                        item.CachedEnd = directEnd;
                        return probe;
                    }
                }

                // 2. Windowed search around fallback paragraph / offset (absorbs any earlier edit shifts)
                int winStart = item.FallbackParagraphStart >= 0
                    ? Math.Max(storyStart, item.FallbackParagraphStart - 512)
                    : Math.Max(storyStart, item.FallbackStartOffset - 512);
                int winEnd = item.FallbackParagraphEnd > item.FallbackParagraphStart
                    ? Math.Min(storyEnd, item.FallbackParagraphEnd + 512)
                    : Math.Min(storyEnd, item.FallbackStartOffset + expected.Length + 512);

                if (winEnd > winStart)
                {
                    Word.Range winRange = storyRange.Duplicate;
                    winRange.SetRange(winStart, winEnd);
                    string winText = CleanWordControlChars(winRange.Text ?? string.Empty);
                    int approxLocal = Math.Max(0, Math.Min(winText.Length, item.FallbackStartOffset - winStart));
                    int bestIdx = FindNearestExactSubstring(winText, CleanWordControlChars(expected), approxLocal);
                    if (bestIdx >= 0)
                    {
                        Word.Range? resolved = ResolveIssueRange(winRange, winText, bestIdx, item.Issue.Length, expected);
                        if (resolved != null)
                        {
                            item.TargetRange = resolved;
                            item.CachedStart = resolved.Start;
                            item.CachedEnd = resolved.End;
                            return resolved;
                        }
                    }
                }
            }
            catch { }

            return null;
        }

        private static int FindNearestExactSubstring(string haystack, string needle, int preferredIndex)
        {
            if (string.IsNullOrEmpty(haystack) || string.IsNullOrEmpty(needle))
                return -1;

            int bestIdx = -1;
            int bestDist = int.MaxValue;
            int pos = 0;
            while (pos <= haystack.Length - needle.Length)
            {
                int hit = haystack.IndexOf(needle, pos, StringComparison.Ordinal);
                if (hit < 0)
                    break;

                int dist = Math.Abs(hit - preferredIndex);
                if (dist < bestDist)
                {
                    bestDist = dist;
                    bestIdx = hit;
                    if (dist == 0)
                        break;
                }
                pos = hit + 1;
            }
            return bestIdx;
        }

        /// <summary>
        /// Scrolls the Word window to the issue's live Word.Range and selects it in the document.
        /// </summary>
        public void SelectAndScrollToIssue(DocumentProofingItem item)
        {
            Word.Range? range = EnsureTargetRangeResolved(null, item);
            if (range == null)
                return;

            try
            {
                range.Select();
                _app.ActiveWindow?.ScrollIntoView(range, true);
            }
            catch
            {
                // Ignore if range is inside an inactive header/footer pane
            }
        }

        /// <summary>
        /// Verifies that the live Word.Range still matches <see cref="ProofingIssue.OriginalText"/> before writing
        /// (crucial when Review &amp; Fix runs modelessly while the user edits text in the background).
        /// If earlier edits shifted offsets slightly within the same paragraph, relocates the nearest exact match;
        /// if the user already fixed or deleted the word manually, marks it resolved and returns null so manual edits are never overwritten.
        /// </summary>
        private Word.Range? TryVerifyOrRelocateLiveTargetRange(Word.Document doc, DocumentProofingItem item)
        {
            Word.Range? r = EnsureTargetRangeResolved(doc, item);
            if (r == null)
                return null;

            string expected = item.Issue.OriginalText ?? string.Empty;
            if (string.IsNullOrEmpty(expected))
                return null;

            try
            {
                string liveText = r.Text ?? string.Empty;
                if (string.Equals(liveText, expected, StringComparison.Ordinal))
                    return r;

                // Attempt safe same-paragraph relocation if user typed earlier in the same paragraph while Review & Fix was open
                if (r.Paragraphs.Count > 0)
                {
                    Word.Range paraRange = r.Paragraphs[1].Range;
                    int paraStart = paraRange.Start;
                    string paraRaw = paraRange.Text ?? string.Empty;
                    int approxLocal = Math.Max(0, r.Start - paraStart);
                    int bestIdx = -1;
                    int bestDist = int.MaxValue;

                    int searchFrom = Math.Max(0, approxLocal - 160);
                    int searchLimit = Math.Min(paraRaw.Length, approxLocal + expected.Length + 160);
                    int idx = searchFrom;
                    while (idx <= searchLimit - expected.Length)
                    {
                        int hit = paraRaw.IndexOf(expected, idx, searchLimit - idx, StringComparison.Ordinal);
                        if (hit < 0)
                            break;

                        int dist = Math.Abs(hit - approxLocal);
                        if (dist < bestDist)
                        {
                            bestDist = dist;
                            bestIdx = hit;
                        }
                        idx = hit + 1;
                    }

                    if (bestIdx >= 0)
                    {
                        Word.Range relocated = paraRange.Duplicate;
                        relocated.SetRange(paraStart + bestIdx, paraStart + bestIdx + expected.Length);
                        if (string.Equals(relocated.Text ?? string.Empty, expected, StringComparison.Ordinal))
                        {
                            item.TargetRange = relocated;
                            item.CachedStart = relocated.Start;
                            item.CachedEnd = relocated.End;
                            return relocated;
                        }
                    }
                }
            }
            catch
            {
                return null;
            }

            // User already edited/fixed this word manually in the background — mark resolved & do not overwrite!
            item.IsResolved = true;
            return null;
        }

        /// <summary>
        /// Replaces a single issue using its live Word.Range and restores its original user underline style
        /// (e.g., preserving wdUnderlineSingle on 'အကြောင်းအရာ ။'). Returns true if applied, false if stale/already edited.
        /// </summary>
        public bool ReplaceIssueInDocument(Word.Document doc, DocumentProofingItem item, string replacementText)
        {
            if (doc == null || item == null)
                return false;

            bool applied = false;
            Word.UndoRecord? undoRecord = null;
            bool startedOwnUndo = false;
            try
            {
                startedOwnUndo = TryBeginOwnUndoRecord(
                    UiLocalizer.Pick($"Myanmar Fix ({replacementText})", $"သတ်ပုံပြင်ဆင်ခြင်း ({replacementText})"),
                    out undoRecord);

                Word.Range? r = TryVerifyOrRelocateLiveTargetRange(doc, item);
                if (r != null)
                {
                    r.Font.Underline = item.OriginalUnderline;
                    r.Font.UnderlineColor = item.OriginalUnderlineColor;
                    r.Text = replacementText;
                    // Re-apply after r.Text assignment in case Word inherited adjacent wavy underline or English NoProofing=0
                    r.Font.Underline = item.OriginalUnderline;
                    r.Font.UnderlineColor = item.OriginalUnderlineColor;
                    if (ContainsMyanmarCharacters(replacementText))
                    {
                        try { r.NoProofing = 1; } catch { }
                    }
                    item.IsResolved = true;
                    applied = true;
                    try { IssueReplacedInDocument?.Invoke(doc, item, replacementText); } catch { }

                    for (int i = _trackedRanges.Count - 1; i >= 0; i--)
                    {
                        if (ReferenceEquals(_trackedRanges[i].Range, r))
                        {
                            _trackedRanges.RemoveAt(i);
                            break;
                        }
                    }
                }
            }
            catch
            {
                // Ignore
            }
            finally
            {
                EndOwnUndoRecord(undoRecord, startedOwnUndo);
            }
            return applied;
        }

        /// <summary>
        /// Replaces all unresolved issues in the document sharing the exact same <paramref name="originalText"/>
        /// in reverse document order inside a SINGLE UndoRecord (Ctrl+Z undoes all at once).
        /// </summary>
        public int ReplaceMatchingIssuesInDocument(
            Word.Document doc,
            IReadOnlyList<DocumentProofingItem> items,
            string originalText,
            string replacementText)
        {
            if (doc == null || items == null || items.Count == 0 || string.IsNullOrEmpty(originalText))
                return 0;

            string targetNorm = UnicodeNormalizer.NormalizeCanonicalOrder(originalText.Trim());
            int replacedCount = 0;
            Word.UndoRecord? undoRecord = null;
            bool startedOwnUndo = false;
            bool prevScreenUpdating = true;

            try
            {
                try { prevScreenUpdating = _app.ScreenUpdating; _app.ScreenUpdating = false; } catch { }
                startedOwnUndo = TryBeginOwnUndoRecord(
                    UiLocalizer.Pick(
                        $"Batch Fix Matching ({originalText} -> {replacementText})",
                        $"တူညီသောအမှားများ တစ်ပြိုင်နက်ပြင်ဆင်ခြင်း ({originalText} -> {replacementText})"),
                    out undoRecord);

                var matching = items
                    .Where(i => !i.IsResolved &&
                                UnicodeNormalizer.NormalizeCanonicalOrder((i.Issue.OriginalText ?? string.Empty).Trim()) == targetNorm)
                    .OrderBy(i => i.StorySlotId)
                    .ThenByDescending(GetSortOffsetSafe)
                    .ToList();

                var resolvedRanges = new HashSet<Word.Range>();
                foreach (var item in matching)
                {
                    try
                    {
                        Word.Range? r = TryVerifyOrRelocateLiveTargetRange(doc, item);
                        if (r == null)
                            continue;

                        r.Font.Underline = item.OriginalUnderline;
                        r.Font.UnderlineColor = item.OriginalUnderlineColor;
                        r.Text = replacementText;
                        r.Font.Underline = item.OriginalUnderline;
                        r.Font.UnderlineColor = item.OriginalUnderlineColor;
                        if (ContainsMyanmarCharacters(replacementText))
                        {
                            try { r.NoProofing = 1; } catch { }
                        }
                        item.IsResolved = true;
                        resolvedRanges.Add(r);
                        replacedCount++;
                        try { IssueReplacedInDocument?.Invoke(doc, item, replacementText); } catch { }
                    }
                    catch
                    {
                        // Continue with remaining occurrences
                    }
                }

                if (resolvedRanges.Count > 0)
                {
                    _trackedRanges.RemoveAll(t => resolvedRanges.Contains(t.Range));
                }
            }
            catch
            {
                // Ignore COM errors
            }
            finally
            {
                EndOwnUndoRecord(undoRecord, startedOwnUndo);
                try { _app.ScreenUpdating = prevScreenUpdating; } catch { }
            }

            return replacedCount;
        }

        /// <summary>
        /// Replaces all unresolved issues that have suggestions in reverse document order inside a SINGLE UndoRecord
        /// so pressing Ctrl+Z once undoes the entire batch.
        /// </summary>
        public int ReplaceAllIssuesInDocument(
            Word.Document doc,
            IReadOnlyList<DocumentProofingItem> items,
            Func<DocumentProofingItem, bool>? filterPredicate = null,
            Action<int, string>? onProgress = null,
            Func<bool>? isCancelled = null)
        {
            if (doc == null || items == null || items.Count == 0)
                return 0;

            int replacedCount = 0;
            Word.UndoRecord? undoRecord = null;
            bool startedOwnUndo = false;
            bool prevScreenUpdating = true;

            try
            {
                try { prevScreenUpdating = _app.ScreenUpdating; _app.ScreenUpdating = false; } catch { }
                startedOwnUndo = TryBeginOwnUndoRecord(
                    UiLocalizer.Pick("Myanmar Fix All", "မြန်မာစာ အမှားအားလုံး တစ်ပြိုင်နက် ပြင်ဆင်ခြင်း"),
                    out undoRecord);

                // Sort by StorySlotId then reverse Range.Start so earlier replacements inside each story/shape never shift later ranges.
                // Always skip Amber 'အနက်သံသယ (Context Check)' warnings so ambiguous meanings require explicit human approval.
                var ordered = items
                    .Where(i => !i.IsResolved &&
                                i.Issue.IsAutoFixSafe &&
                                (filterPredicate == null || filterPredicate(i)))
                    .OrderBy(i => i.StorySlotId)
                    .ThenByDescending(GetSortOffsetSafe)
                    .ToList();

                var resolvedRanges = new HashSet<Word.Range>();
                var touchedMainIntervals = new List<(int Start, int End)>(Math.Min(ordered.Count, 256));
                var pumpWatch = System.Diagnostics.Stopwatch.StartNew();

                for (int idx = 0; idx < ordered.Count; idx++)
                {
                    if (isCancelled != null && isCancelled())
                        break;

                    var item = ordered[idx];
                    try
                    {
                        Word.Range? r = TryVerifyOrRelocateLiveTargetRange(doc, item);
                        if (r == null)
                            continue;

                        string topReplacement = item.Issue.Suggestions[0].Replacement;
                        r.Font.Underline = item.OriginalUnderline;
                        r.Font.UnderlineColor = item.OriginalUnderlineColor;
                        r.Text = topReplacement;
                        r.Font.Underline = item.OriginalUnderline;
                        r.Font.UnderlineColor = item.OriginalUnderlineColor;
                        if (ContainsMyanmarCharacters(topReplacement))
                        {
                            try { r.NoProofing = 1; } catch { }
                        }
                        item.IsResolved = true;
                        resolvedRanges.Add(r);
                        replacedCount++;
                        try { IssueReplacedInDocument?.Invoke(doc, item, topReplacement); } catch { }

                        if (item.StorySlotId == 0 && item.StoryType == Word.WdStoryType.wdMainTextStory)
                        {
                            try { touchedMainIntervals.Add((r.Start, r.End)); } catch { }
                        }
                        else if (item.OriginalUnderline == Word.WdUnderline.wdUnderlineNone)
                        {
                            ScrubResidualWavyUnderlines(r);
                        }
                    }
                    catch
                    {
                        // Continue with remaining items
                    }

                    if (pumpWatch.ElapsedMilliseconds >= 110)
                    {
                        pumpWatch.Restart();
                        int pct = ((idx + 1) * 95) / Math.Max(1, ordered.Count);
                        onProgress?.Invoke(
                            pct,
                            UiLocalizer.Pick(
                                $"⏳ Fixing... {idx + 1:N0}/{ordered.Count:N0}",
                                $"⏳ ပြင်ဆင်နေသည်... {idx + 1:N0}/{ordered.Count:N0}"));
                        Application.DoEvents();
                    }
                }

                if (resolvedRanges.Count > 0)
                {
                    _trackedRanges.RemoveAll(t => resolvedRanges.Contains(t.Range));
                }

                ScrubCoalescedMainStoryIntervals(doc, touchedMainIntervals);

                if (IsVisualUnderlineEnabled)
                {
                    foreach (var rem in items.Where(i => !i.IsResolved && i.TargetRange != null))
                    {
                        try
                        {
                            rem.TargetRange!.Font.Underline = Word.WdUnderline.wdUnderlineWavy;
                            rem.TargetRange!.Font.UnderlineColor = GetUnderlineColorForIssue(rem.Issue);
                        }
                        catch { }
                    }
                }
            }
            finally
            {
                EndOwnUndoRecord(undoRecord, startedOwnUndo);
                try { _app.ScreenUpdating = prevScreenUpdating; } catch { }
            }

            return replacedCount;
        }

        /// <summary>
        /// Replaces only the exact <see cref="DocumentProofingItem"/> spans approved (☑) by the user in the
        /// Safe Fix-All Preview Checklist Dialog, wrapped inside a single Word UndoRecord so Ctrl+Z undoes the batch cleanly.
        /// </summary>
        public int ReplaceApprovedIssuesInDocument(
            Word.Document doc,
            IEnumerable<DocumentProofingItem> items,
            IReadOnlyDictionary<DocumentProofingItem, string> approvedReplacements,
            Action<int, string>? onProgress = null,
            Func<bool>? isCancelled = null)
        {
            if (doc == null || items == null || approvedReplacements == null || approvedReplacements.Count == 0)
                return 0;

            int replacedCount = 0;
            Word.UndoRecord? undoRecord = null;
            bool startedOwnUndo = false;
            bool prevScreenUpdating = true;

            try
            {
                try { prevScreenUpdating = _app.ScreenUpdating; _app.ScreenUpdating = false; } catch { }
                startedOwnUndo = TryBeginOwnUndoRecord(
                    UiLocalizer.Pick("Myanmar Fix Approved Issues", "မြန်မာစာ စိစစ်ရွေးချယ်ထားသော အမှားများ ပြင်ဆင်ခြင်း"),
                    out undoRecord);

                var allList = items as IReadOnlyList<DocumentProofingItem> ?? items.ToList();
                var ordered = allList
                    .Where(i => !i.IsResolved &&
                                approvedReplacements.TryGetValue(i, out string? rep) &&
                                !string.IsNullOrEmpty(rep))
                    .OrderBy(i => i.StorySlotId)
                    .ThenByDescending(GetSortOffsetSafe)
                    .ToList();

                var resolvedRanges = new HashSet<Word.Range>();
                var touchedMainIntervals = new List<(int Start, int End)>(Math.Min(ordered.Count, 256));
                var pumpWatch = System.Diagnostics.Stopwatch.StartNew();

                for (int idx = 0; idx < ordered.Count; idx++)
                {
                    if (isCancelled != null && isCancelled())
                        break;

                    var item = ordered[idx];
                    if (!approvedReplacements.TryGetValue(item, out string? chosenReplacement) || string.IsNullOrEmpty(chosenReplacement))
                        continue;

                    try
                    {
                        Word.Range? r = TryVerifyOrRelocateLiveTargetRange(doc, item);
                        if (r == null)
                            continue;

                        r.Font.Underline = item.OriginalUnderline;
                        r.Font.UnderlineColor = item.OriginalUnderlineColor;
                        r.Text = chosenReplacement;
                        r.Font.Underline = item.OriginalUnderline;
                        r.Font.UnderlineColor = item.OriginalUnderlineColor;
                        if (ContainsMyanmarCharacters(chosenReplacement))
                        {
                            try { r.NoProofing = 1; } catch { }
                        }
                        item.IsResolved = true;
                        resolvedRanges.Add(r);
                        replacedCount++;
                        try { IssueReplacedInDocument?.Invoke(doc, item, chosenReplacement); } catch { }

                        if (item.StorySlotId == 0 && item.StoryType == Word.WdStoryType.wdMainTextStory)
                        {
                            try { touchedMainIntervals.Add((r.Start, r.End)); } catch { }
                        }
                        else if (item.OriginalUnderline == Word.WdUnderline.wdUnderlineNone)
                        {
                            ScrubResidualWavyUnderlines(r);
                        }
                    }
                    catch
                    {
                        // Continue with remaining items
                    }

                    if (pumpWatch.ElapsedMilliseconds >= 110)
                    {
                        pumpWatch.Restart();
                        int pct = ((idx + 1) * 95) / Math.Max(1, ordered.Count);
                        onProgress?.Invoke(
                            pct,
                            UiLocalizer.Pick(
                                $"⏳ Fixing... {idx + 1:N0}/{ordered.Count:N0}",
                                $"⏳ ပြင်ဆင်နေသည်... {idx + 1:N0}/{ordered.Count:N0}"));
                        Application.DoEvents();
                    }
                }

                if (resolvedRanges.Count > 0)
                {
                    _trackedRanges.RemoveAll(t => resolvedRanges.Contains(t.Range));
                }

                ScrubCoalescedMainStoryIntervals(doc, touchedMainIntervals);

                if (IsVisualUnderlineEnabled)
                {
                    foreach (var rem in allList.Where(i => !i.IsResolved && i.TargetRange != null))
                    {
                        try
                        {
                            rem.TargetRange!.Font.Underline = Word.WdUnderline.wdUnderlineWavy;
                            rem.TargetRange!.Font.UnderlineColor = GetUnderlineColorForIssue(rem.Issue);
                        }
                        catch { }
                    }
                }
            }
            finally
            {
                EndOwnUndoRecord(undoRecord, startedOwnUndo);
                try { _app.ScreenUpdating = prevScreenUpdating; } catch { }
            }

            return replacedCount;
        }

        private static int GetSortOffsetSafe(DocumentProofingItem item)
        {
            if (item.TargetRange != null)
            {
                try { return item.TargetRange.Start; } catch { }
            }
            return item.FallbackStartOffset;
        }

        private static void ScrubCoalescedMainStoryIntervals(Word.Document doc, List<(int Start, int End)> intervals)
        {
            if (intervals.Count == 0)
                return;

            try
            {
                Word.Range content = doc.Content;
                int docEnd = content.End;
                intervals.Sort((a, b) => a.Start.CompareTo(b.Start));

                int curStart = Math.Max(0, intervals[0].Start - 48);
                int curEnd = Math.Min(docEnd, intervals[0].End + 48);

                for (int i = 1; i < intervals.Count; i++)
                {
                    int nextStart = Math.Max(0, intervals[i].Start - 48);
                    int nextEnd = Math.Min(docEnd, intervals[i].End + 48);
                    if (nextStart <= curEnd + 512)
                    {
                        if (nextEnd > curEnd)
                            curEnd = nextEnd;
                    }
                    else
                    {
                        if (curEnd > curStart)
                        {
                            Word.Range span = doc.Range(curStart, curEnd);
                            ScrubResidualWavyUnderlines(span);
                        }
                        curStart = nextStart;
                        curEnd = nextEnd;
                    }
                }

                if (curEnd > curStart)
                {
                    Word.Range span = doc.Range(curStart, curEnd);
                    ScrubResidualWavyUnderlines(span);
                }
            }
            catch { }
        }

        /// <summary>
        /// Strips all temporary Red/Blue/Amber/Purple wavy underlines across the document and restores original user underlines
        /// (such as wdUnderlineSingle on 'အကြောင်းအရာ ။' or wdUnderlineDouble headings).
        /// </summary>
        public void StripAllProofingUnderlines(
            Word.Document doc,
            bool clearTrackingList = true,
            bool scrubUntrackedAcrossAllStories = false)
        {
            if (doc == null) return;

            bool wasSaved = false;
            try { wasSaved = doc.Saved; } catch { }
            Word.UndoRecord? undoRecord = null;
            bool startedOwnUndo = false;
            bool prevScreenUpdating = true;

            try
            {
                try { prevScreenUpdating = _app.ScreenUpdating; _app.ScreenUpdating = false; } catch { }
                startedOwnUndo = TryBeginOwnUndoRecord(
                    UiLocalizer.Pick("Clear Myanmar Proofing Underlines", "မြန်မာစာ မျဉ်းလှိုင်းများ ဖယ်ရှားခြင်း"),
                    out undoRecord);

                for (int i = _trackedRanges.Count - 1; i >= 0; i--)
                {
                    var tracked = _trackedRanges[i];
                    if (!ReferenceEquals(tracked.Document, doc))
                        continue;

                    try
                    {
                        tracked.Range.Font.Underline = tracked.OriginalUnderline;
                        tracked.Range.Font.UnderlineColor = tracked.OriginalUnderlineColor;
                    }
                    catch
                    {
                        // Ignore deleted range
                    }

                    if (clearTrackingList)
                    {
                        _trackedRanges.RemoveAt(i);
                    }
                }

                if (clearTrackingList || scrubUntrackedAcrossAllStories)
                {
                    // Scrub any residual, inherited, or baked wdUnderlineWavy across ALL stories & shapes
                    // (< 2ms via native C++ Find when clean, 100% preserving user wdUnderlineSingle / wdUnderlineDouble / hyperlinks!).
                    ScrubAllWavyUnderlinesAcrossAllStories(doc);
                    if (clearTrackingList)
                    {
                        _documentsWithAppliedWavy.Remove(doc);
                    }
                }
            }
            catch
            {
                // Ignore
            }
            finally
            {
                EndOwnUndoAndPreserveSaved(undoRecord, startedOwnUndo, doc, wasSaved);
                try { _app.ScreenUpdating = prevScreenUpdating; } catch { }
            }
        }

        /// <summary>
        /// Auto-heals an opened .docx that already contains old baked-in <c>wdUnderlineWavy</c> formatting
        /// (e.g., from Save As in an earlier version) before the add-in applies fresh proofing underlines,
        /// preserving <c>wdUnderlineSingle</c>, <c>wdUnderlineDouble</c>, hyperlinks, and <c>Document.Saved</c>.
        /// </summary>
        public int HealPreExistingBakedWavyUnderlinesOnce(Word.Document? doc)
        {
            if (doc == null || !_bakedWavyHealedDocuments.Add(doc))
                return 0;

            if (GetTrackedCountForDocument(doc) > 0)
                return 0;

            bool wasSaved = false;
            try { wasSaved = doc.Saved; } catch { }
            Word.UndoRecord? undoRecord = null;
            bool startedOwnUndo = false;
            bool prevScreenUpdating = true;
            int healed = 0;

            try
            {
                try { prevScreenUpdating = _app.ScreenUpdating; _app.ScreenUpdating = false; } catch { }
                startedOwnUndo = TryBeginOwnUndoRecord(
                    UiLocalizer.Pick("Heal Saved Wavy Underlines", "သိမ်းမိသော မျဉ်းလှိုင်းဟောင်းများ သန့်စင်ခြင်း"),
                    out undoRecord);
                healed = ScrubAllWavyUnderlinesAcrossAllStories(doc);
            }
            catch
            {
                // Ignore protected document errors
            }
            finally
            {
                EndOwnUndoAndPreserveSaved(undoRecord, startedOwnUndo, doc, wasSaved);
                try { _app.ScreenUpdating = prevScreenUpdating; } catch { }
            }

            return healed;
        }

        /// <summary>
        /// Restores tracked user underlines and deep-scrubs all wavy underlines across either a selected range
        /// or every story &amp; shape in <paramref name="doc"/>, returning the total number of wavy runs removed.
        /// Caller controls <c>UndoRecord</c> and <c>Document.Saved</c> so user-invoked 1-Click Cleanup stays saveable &amp; Ctrl+Z undoable.
        /// </summary>
        public int DeepRemoveWavyUnderlinesInScope(Word.Document doc, Word.Range? selectionScope = null)
        {
            if (doc == null)
                return 0;

            int removed = 0;
            if (selectionScope != null)
            {
                int selStart = selectionScope.Start;
                int selEnd = selectionScope.End;
                for (int i = _trackedRanges.Count - 1; i >= 0; i--)
                {
                    var tracked = _trackedRanges[i];
                    if (!ReferenceEquals(tracked.Document, doc))
                        continue;

                    try
                    {
                        int rs = tracked.Range.Start;
                        int re = tracked.Range.End;
                        if (re > selStart && rs < selEnd)
                        {
                            if (IsAnyWavyUnderlineStyle(tracked.Range.Font.Underline))
                                removed++;
                            tracked.Range.Font.Underline = tracked.OriginalUnderline;
                            tracked.Range.Font.UnderlineColor = tracked.OriginalUnderlineColor;
                            _trackedRanges.RemoveAt(i);
                        }
                    }
                    catch
                    {
                        _trackedRanges.RemoveAt(i);
                    }
                }

                removed += ScrubResidualWavyUnderlines(selectionScope);
                return removed;
            }

            if (ReferenceEquals(_pendingRestoreDoc, doc))
            {
                ClearPendingSaveOrPrintRestoreState();
            }

            for (int i = _trackedRanges.Count - 1; i >= 0; i--)
            {
                var tracked = _trackedRanges[i];
                if (!ReferenceEquals(tracked.Document, doc))
                    continue;

                try
                {
                    if (IsAnyWavyUnderlineStyle(tracked.Range.Font.Underline))
                        removed++;
                    tracked.Range.Font.Underline = tracked.OriginalUnderline;
                    tracked.Range.Font.UnderlineColor = tracked.OriginalUnderlineColor;
                }
                catch { }

                _trackedRanges.RemoveAt(i);
            }

            removed += ScrubAllWavyUnderlinesAcrossAllStories(doc);
            _documentsWithAppliedWavy.Remove(doc);
            _bakedWavyHealedDocuments.Add(doc);
            return removed;
        }

        /// <summary>
        /// Hides all wavy underlines on the page while keeping every cached <see cref="DocumentProofingItem"/>
        /// and Task Pane card 100% live and navigable.
        /// </summary>
        public void HideVisualUnderlinesKeepIssues(Word.Document? doc)
        {
            IsVisualUnderlineEnabled = false;
            ClearPendingSaveOrPrintRestoreState();
            if (doc != null)
            {
                StripAllProofingUnderlines(doc, clearTrackingList: true, scrubUntrackedAcrossAllStories: true);
            }
        }

        /// <summary>
        /// Re-enables on-page wavy underlines and immediately paints wavy underlines back onto active cached issues.
        /// </summary>
        public void ShowVisualUnderlinesForCachedIssues(
            Word.Document? doc,
            IReadOnlyList<DocumentProofingItem>? cachedItems,
            int maxLiveUnderlines = MaxLiveWavyUnderlinesPerDocument)
        {
            IsVisualUnderlineEnabled = true;
            if (doc == null || cachedItems == null || cachedItems.Count == 0)
                return;

            int cap = Math.Max(10, maxLiveUnderlines);
            ExecuteInSharedProofingBatch(doc, () =>
            {
                int tracked = GetTrackedCountForDocument(doc);
                for (int i = 0; i < cachedItems.Count && tracked < cap; i++)
                {
                    var item = cachedItems[i];
                    if (item == null || item.IsResolved)
                        continue;

                    Word.Range? r = EnsureTargetRangeResolved(doc, item);
                    if (r == null)
                        continue;

                    try
                    {
                        string live = CleanWordControlChars(r.Text ?? string.Empty);
                        string expected = CleanWordControlChars(item.Issue.OriginalText ?? string.Empty);
                        if (!string.Equals(live, expected, StringComparison.Ordinal))
                            continue;

                        Word.WdUnderline origUl = r.Font.Underline;
                        Word.WdColor origCol = Word.WdColor.wdColorAutomatic;
                        if (origUl != Word.WdUnderline.wdUnderlineNone &&
                            !IsAnyWavyUnderlineStyle(origUl) &&
                            (int)origUl != 9999999)
                        {
                            origCol = r.Font.UnderlineColor;
                        }
                        else
                        {
                            origUl = Word.WdUnderline.wdUnderlineNone;
                        }

                        Word.WdColor appCol = GetUnderlineColorForIssue(item.Issue);
                        r.Font.Underline = Word.WdUnderline.wdUnderlineWavy;
                        r.Font.UnderlineColor = appCol;
                        item.OriginalUnderline = origUl;
                        item.OriginalUnderlineColor = origCol;
                        _documentsWithAppliedWavy.Add(doc);
                        _trackedRanges.Add(new TrackedRangeState
                        {
                            Document = doc,
                            Range = r,
                            StorySlotId = item.StorySlotId,
                            CachedStart = r.Start,
                            CachedEnd = r.End,
                            OriginalUnderline = origUl,
                            OriginalUnderlineColor = origCol,
                            AppliedUnderlineColor = appCol
                        });
                        tracked++;
                    }
                    catch { }
                }
            });
        }

        public static int ScrubAllWavyUnderlinesAcrossAllStories(Word.Document doc)
        {
            if (doc == null)
                return 0;

            int total = 0;
            try
            {
                foreach (Word.Range story in WordDocumentToolkitService.EnumerateDocumentStories(doc))
                {
                    total += ScrubResidualWavyUnderlines(story);
                }
            }
            catch
            {
                try { total += ScrubResidualWavyUnderlines(doc.Content); } catch { }
            }
            return total;
        }

        /// <summary>
        /// Called on DocumentBeforeSave and DocumentBeforePrint:
        /// Strips temporary AND residual wavy underlines across all stories before Word saves/prints.
        /// When <paramref name="isModalOrBackstageFlow"/> is <c>true</c> (<c>Save As</c>, <c>Browse</c>, <c>Export PDF</c>, or <c>Print</c>),
        /// never re-applies wavy underlines while the Save As / Print dialog or Backstage view is open — restoring only after
        /// the save dialog completes or when the user returns to the document canvas.
        /// </summary>
        public void TemporarilyStripForSaveOrPrint(Word.Document doc) =>
            TemporarilyStripForSaveOrPrint(doc, isModalOrBackstageFlow: false);

        public void TemporarilyStripForSaveOrPrint(Word.Document doc, bool isModalOrBackstageFlow)
        {
            if (doc == null) return;

            StripAllProofingUnderlines(doc, clearTrackingList: false, scrubUntrackedAcrossAllStories: true);
            if (!IsVisualUnderlineEnabled)
            {
                ClearPendingSaveOrPrintRestoreState();
                return;
            }

            _pendingRestoreDoc = doc;
            _pendingRestoreIsModalOrBackstage = isModalOrBackstageFlow;
            _pendingPreSaveFullName = SafeGetDocumentFullName(doc);
            _pendingStripStartedUtc = DateTime.UtcNow;
            _pendingModalClosedSeenUtc = DateTime.MinValue;
            _pendingDeferralTicks = 0;
            _postSaveRestoreTimer.Stop();
            _postSaveRestoreTimer.Start();
        }

        /// <summary>
        /// Called when the user clicks or moves the cursor back inside the document editor after a Backstage
        /// <c>Save As</c>, <c>Export PDF</c>, or <c>Print</c> flow so wavy underlines smoothly reappear once editing resumes.
        /// </summary>
        public void NotifyUserReturnedToDocument(Word.Document? doc)
        {
            if (doc == null || _pendingRestoreDoc == null || !ReferenceEquals(_pendingRestoreDoc, doc))
                return;
            if (!IsVisualUnderlineEnabled)
            {
                ClearPendingSaveOrPrintRestoreState();
                return;
            }
            if ((DateTime.UtcNow - _pendingStripStartedUtc).TotalMilliseconds < 750)
                return;
            if (IsWordModalDialogOpen(doc))
                return;

            RestorePendingTrackedUnderlinesNow();
        }

        private void ClearPendingSaveOrPrintRestoreState()
        {
            _postSaveRestoreTimer.Stop();
            _pendingRestoreDoc = null;
            _pendingRestoreIsModalOrBackstage = false;
            _pendingPreSaveFullName = string.Empty;
            _pendingStripStartedUtc = DateTime.MinValue;
            _pendingModalClosedSeenUtc = DateTime.MinValue;
            _pendingDeferralTicks = 0;
        }

        private static string SafeGetDocumentFullName(Word.Document doc)
        {
            try { return doc.FullName ?? string.Empty; }
            catch { return string.Empty; }
        }

        private bool IsWordModalDialogOpen(Word.Document doc)
        {
            try
            {
                int docWinHwnd = 0;
                try { docWinHwnd = doc.ActiveWindow?.Hwnd ?? _app.ActiveWindow?.Hwnd ?? 0; } catch { }
                if (docWinHwnd != 0 && !IsWindowEnabled(new IntPtr(docWinHwnd)))
                    return true;

                IntPtr activeHwnd = GetActiveWindow();
                if (activeHwnd != IntPtr.Zero)
                {
                    var cls = new System.Text.StringBuilder(64);
                    if (GetClassName(activeHwnd, cls, cls.Capacity) > 0)
                    {
                        string clsName = cls.ToString();
                        if (!string.Equals(clsName, "OpusApp", StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                }
            }
            catch { }
            return false;
        }

        private void OnPostSaveRestoreTimerTick(object? sender, EventArgs e)
        {
            Word.Document? doc = _pendingRestoreDoc;
            if (doc == null || !IsVisualUnderlineEnabled)
            {
                ClearPendingSaveOrPrintRestoreState();
                return;
            }

            _pendingDeferralTicks++;
            if (_pendingDeferralTicks > 1200)
            {
                // Safety timeout (~11 minutes): stop background timer; NotifyUserReturnedToDocument will still restore on click.
                _postSaveRestoreTimer.Stop();
                return;
            }

            // Never restore while any modal Save As (#32770) or Print dialog is open!
            if (IsWordModalDialogOpen(doc))
            {
                _pendingModalClosedSeenUtc = DateTime.MinValue;
                return;
            }

            if (_pendingRestoreIsModalOrBackstage)
            {
                // In Save As / Export PDF / Print flows, only auto-restore from timer if doc.FullName already changed
                // (proving Word finished writing the new Save As file) AND 900 ms settle time has elapsed after dialog close.
                // Otherwise (Backstage Save a Copy / Export PDF / Cancel), wait cleanly for NotifyUserReturnedToDocument!
                string currentFullName = SafeGetDocumentFullName(doc);
                bool fullNameChanged = !string.IsNullOrEmpty(currentFullName) &&
                                       !string.Equals(currentFullName, _pendingPreSaveFullName, StringComparison.OrdinalIgnoreCase);
                if (!fullNameChanged)
                {
                    if (_pendingDeferralTicks >= 30)
                    {
                        _postSaveRestoreTimer.Stop();
                    }
                    return;
                }

                if (_pendingModalClosedSeenUtc == DateTime.MinValue)
                {
                    _pendingModalClosedSeenUtc = DateTime.UtcNow;
                    return;
                }
                if ((DateTime.UtcNow - _pendingModalClosedSeenUtc).TotalMilliseconds < 900)
                {
                    return;
                }
            }

            RestorePendingTrackedUnderlinesNow();
        }

        private void RestorePendingTrackedUnderlinesNow()
        {
            Word.Document? doc = _pendingRestoreDoc;
            ClearPendingSaveOrPrintRestoreState();

            if (doc == null || !IsVisualUnderlineEnabled)
                return;

            Word.UndoRecord? undoRecord = null;
            bool startedOwnUndo = false;
            try
            {
                startedOwnUndo = TryBeginOwnUndoRecord(
                    UiLocalizer.Pick("Restore Myanmar Proofing Underlines", "မြန်မာစာ မျဉ်းလှိုင်းများ ပြန်လည်ဖော်ပြခြင်း"),
                    out undoRecord);

                foreach (var tracked in _trackedRanges)
                {
                    if (!ReferenceEquals(tracked.Document, doc))
                        continue;

                    try
                    {
                        tracked.Range.Font.Underline = Word.WdUnderline.wdUnderlineWavy;
                        tracked.Range.Font.UnderlineColor = tracked.AppliedUnderlineColor;
                    }
                    catch
                    {
                        // Ignore
                    }
                }
            }
            catch
            {
                // Ignore
            }
            finally
            {
                // Always keep doc.Saved = true after post-save/post-print restoration
                EndOwnUndoAndPreserveSaved(undoRecord, startedOwnUndo, doc, wasSaved: true);
            }
        }

        private struct VisibleCharSpan
        {
            public int VisibleStart;
            public int VisibleLength;
            public int StoryStart;
            public int StoryEnd;
        }

        /// <summary>
        /// Resolves the exact live <see cref="Word.Range"/> for a proofing issue inside <paramref name="containerRange"/>,
        /// accurately compensating for hidden field codes (such as HYPERLINK URLs, Wikipedia [1] citations, footnotes,
        /// TOC/cross-reference fields, or inline shapes) where <c>Range.Start</c> includes hidden field characters
        /// while <c>Range.Text</c> contains only visible display text.
        /// </summary>
        public Word.Range? ResolveIssueRange(
            Word.Range containerRange,
            string rawOrCleanedContainerText,
            int issueStartIndex,
            int issueLength,
            string expectedText)
        {
            List<VisibleCharSpan>? lazyMap = null;
            return ResolveIssueRange(
                containerRange,
                CleanWordControlChars(rawOrCleanedContainerText ?? string.Empty),
                issueStartIndex,
                issueLength,
                expectedText,
                ref lazyMap);
        }

        private static Word.Range? ResolveIssueRange(
            Word.Range containerRange,
            string cleanedContainerText,
            int issueStartIndex,
            int issueLength,
            string expectedText,
            ref List<VisibleCharSpan>? lazyCharMap)
        {
            if (containerRange == null || issueLength <= 0 || issueStartIndex < 0)
                return null;

            string cleanExpected = CleanWordControlChars(expectedText ?? string.Empty);
            if (string.IsNullOrEmpty(cleanExpected))
                return null;

            int containerStart = containerRange.Start;
            int containerEnd = containerRange.End;
            if (containerEnd <= containerStart)
                return null;

            // Tier 1: Fast O(1) 1:1 Story Offset Path (handles all normal plain-text paragraphs with zero extra COM overhead)
            int directStart = containerStart + issueStartIndex;
            int directEnd = directStart + issueLength;
            if (directStart >= containerStart && directEnd <= containerEnd)
            {
                try
                {
                    Word.Range direct = containerRange.Duplicate;
                    direct.SetRange(directStart, directEnd);
                    string directText = CleanWordControlChars(direct.Text ?? string.Empty);
                    if (string.Equals(directText, cleanExpected, StringComparison.Ordinal))
                    {
                        return direct;
                    }
                }
                catch { }
            }

            // Tier 1a: Exact Floating-Shape Anchor & Table-Cell Offset Path (O(1) even for >10 floating shapes or >255-char spans).
            // In Word COM, K floating shapes anchored to a paragraph occupy K invisible COM positions at containerStart..containerStart+K
            // (not present in Range.Text), and a table cell's trailing "\r\a" occupies 1 COM unit for 2 .NET chars.
            int unitDelta = (containerEnd - containerStart) - cleanedContainerText.Length;
            if (unitDelta != 0)
            {
                for (int extra = 0; extra <= 1; extra++)
                {
                    int shiftedStart = directStart + unitDelta + extra;
                    int shiftedEnd = shiftedStart + issueLength;
                    if (shiftedStart != directStart && shiftedStart >= containerStart && shiftedEnd <= containerEnd)
                    {
                        try
                        {
                            Word.Range shifted = containerRange.Duplicate;
                            shifted.SetRange(shiftedStart, shiftedEnd);
                            string shiftedText = CleanWordControlChars(shifted.Text ?? string.Empty);
                            if (string.Equals(shiftedText, cleanExpected, StringComparison.Ordinal))
                            {
                                return shifted;
                            }
                        }
                        catch { }
                    }
                }
            }

            // Tier 1b: Bounded arithmetic offset probe (±10 chars) for list-numbered / zero-width / soft-hyphen paragraphs
            // without touching Word.Find or O(N) Characters COM collections.
            int lenDrift = Math.Abs((containerEnd - containerStart) - cleanedContainerText.Length);
            if (lenDrift <= 16)
            {
                try
                {
                    string strippedExp = StripInvisibleFormatChars(cleanExpected);
                    for (int delta = 1; delta <= 10; delta++)
                    {
                        for (int sign = 1; sign >= -1; sign -= 2)
                        {
                            int pStart = directStart + (delta * sign);
                            int pEnd = pStart + issueLength;
                            if (pStart < containerStart || pEnd > containerEnd)
                                continue;

                            Word.Range probe = containerRange.Duplicate;
                            probe.SetRange(pStart, pEnd);
                            string probeClean = CleanWordControlChars(probe.Text ?? string.Empty);
                            if (string.Equals(probeClean, cleanExpected, StringComparison.Ordinal) ||
                                (!string.IsNullOrEmpty(strippedExp) &&
                                 string.Equals(StripInvisibleFormatChars(probeClean), strippedExp, StringComparison.Ordinal)))
                            {
                                return probe;
                            }
                        }
                    }
                }
                catch { }
            }

            // Tier 2: Hyperlink / Field-Aware Exact Nth-Occurrence Word.Find inside containerRange
            int targetOccurrence = CountOccurrencesUpTo(cleanedContainerText, cleanExpected, issueStartIndex);
            string nonNullExpected = expectedText ?? string.Empty;
            if (nonNullExpected.Length > 0 && nonNullExpected.IndexOfAny(new[] { '^', '\r', '\n', '\a', '\v', '\f' }) < 0)
            {
                try
                {
                    Word.Range findScope = containerRange.Duplicate;
                    findScope.SetRange(containerStart, containerEnd);
                    Word.Find find = findScope.Find;
                    find.ClearFormatting();
                    find.Format = false;
                    find.MatchCase = true;
                    find.MatchWholeWord = false;
                    find.MatchWildcards = false;
                    find.MatchSoundsLike = false;
                    find.MatchAllWordForms = false;
                    try { find.MatchDiacritics = true; } catch { }
                    try { find.MatchControl = true; } catch { }

                    int seenExact = 0;
                    int guard = 0;
                    int prevNextPos = -1;
                    while (guard++ < 32)
                    {
                        find.Text = expectedText;
                        find.Forward = true;
                        find.Wrap = Word.WdFindWrap.wdFindStop;
                        if (!find.Execute())
                            break;

                        int hitStart = findScope.Start;
                        int hitEnd = findScope.End;
                        if (hitStart < containerStart || hitEnd > containerEnd)
                            break;

                        string hitText = CleanWordControlChars(findScope.Text ?? string.Empty);
                        if (string.Equals(hitText, cleanExpected, StringComparison.Ordinal))
                        {
                            seenExact++;
                            if (seenExact >= targetOccurrence)
                            {
                                Word.Range exactHit = containerRange.Duplicate;
                                exactHit.SetRange(hitStart, hitEnd);
                                return exactHit;
                            }
                        }

                        int nextPos = hitStart + 1;
                        if (nextPos <= prevNextPos || nextPos >= containerEnd)
                            break;
                        prevNextPos = nextPos;
                        findScope.SetRange(nextPos, containerEnd);
                    }
                }
                catch { }
            }

            // Tier 3: Bounded Visible-Character Subrange Mapper Fallback (strictly capped to short hyperlinked/field paragraphs <= 320 chars)
            if ((containerEnd - containerStart) > 320)
                return null;

            try
            {
                if (lazyCharMap == null)
                {
                    lazyCharMap = BuildVisibleCharacterMap(containerRange, containerStart, containerEnd);
                }

                return ResolveFromVisibleCharacterMap(
                    containerRange,
                    lazyCharMap,
                    containerStart,
                    containerEnd,
                    issueStartIndex,
                    issueLength,
                    cleanExpected);
            }
            catch
            {
                return null;
            }
        }

        private static int CountOccurrencesUpTo(string text, string pattern, int targetStartIndex)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(pattern))
                return 1;

            int count = 0;
            int searchFrom = 0;
            while (searchFrom <= targetStartIndex && searchFrom < text.Length)
            {
                int idx = text.IndexOf(pattern, searchFrom, StringComparison.Ordinal);
                if (idx < 0 || idx > targetStartIndex)
                    break;
                count++;
                searchFrom = idx + 1;
            }
            return Math.Max(1, count);
        }

        private static List<VisibleCharSpan> BuildVisibleCharacterMap(Word.Range containerRange, int containerStart, int containerEnd)
        {
            const int MaxVisibleCharMapSpan = 320;
            var map = new List<VisibleCharSpan>(128);
            if ((containerEnd - containerStart) > MaxVisibleCharMapSpan)
                return map;

            Word.Range iterRange = containerRange.Duplicate;
            try
            {
                iterRange.TextRetrievalMode.IncludeFieldCodes = false;
                iterRange.TextRetrievalMode.IncludeHiddenText = false;
            }
            catch { }

            int visiblePos = 0;
            int charGuard = 0;
            foreach (Word.Range ch in iterRange.Characters)
            {
                if (++charGuard > MaxVisibleCharMapSpan)
                    break;

                string rawCh = ch.Text ?? string.Empty;
                if (rawCh.Length == 0)
                    continue;

                int sStart = ch.Start;
                int sEnd = ch.End;
                int cleanStart = sStart;
                int cleanEnd = sEnd;

                // If a character immediately adjacent to a HYPERLINK field includes hidden field-code offsets in ch.Start..ch.End,
                // narrow cleanStart..cleanEnd to the exact visible character positions so hyperlinks are never overwritten.
                if (sEnd - sStart > rawCh.Length)
                {
                    try
                    {
                        Word.Range tailProbe = containerRange.Duplicate;
                        tailProbe.SetRange(Math.Max(containerStart, sEnd - rawCh.Length), sEnd);
                        if (string.Equals(tailProbe.Text, rawCh, StringComparison.Ordinal))
                        {
                            cleanStart = sEnd - rawCh.Length;
                            cleanEnd = sEnd;
                        }
                        else
                        {
                            Word.Range headProbe = containerRange.Duplicate;
                            headProbe.SetRange(sStart, Math.Min(containerEnd, sStart + rawCh.Length));
                            if (string.Equals(headProbe.Text, rawCh, StringComparison.Ordinal))
                            {
                                cleanStart = sStart;
                                cleanEnd = sStart + rawCh.Length;
                            }
                        }
                    }
                    catch { }
                }

                map.Add(new VisibleCharSpan
                {
                    VisibleStart = visiblePos,
                    VisibleLength = rawCh.Length,
                    StoryStart = cleanStart,
                    StoryEnd = cleanEnd
                });
                visiblePos += rawCh.Length;
            }

            return map;
        }

        private static Word.Range? ResolveFromVisibleCharacterMap(
            Word.Range containerRange,
            List<VisibleCharSpan> map,
            int containerStart,
            int containerEnd,
            int issueStart,
            int issueLength,
            string cleanExpected)
        {
            if (map.Count == 0)
                return null;

            int issueEnd = issueStart + issueLength;
            int resolvedStoryStart = -1;
            int resolvedStoryEnd = -1;

            for (int i = 0; i < map.Count; i++)
            {
                VisibleCharSpan sp = map[i];
                int spVisEnd = sp.VisibleStart + sp.VisibleLength;

                if (resolvedStoryStart < 0 && issueStart >= sp.VisibleStart && issueStart < spVisEnd)
                {
                    int delta = issueStart - sp.VisibleStart;
                    resolvedStoryStart = sp.StoryStart + delta;
                }

                if (issueEnd > sp.VisibleStart && issueEnd <= spVisEnd)
                {
                    int deltaFromStart = issueEnd - sp.VisibleStart;
                    resolvedStoryEnd = (sp.StoryEnd - sp.StoryStart == sp.VisibleLength)
                        ? sp.StoryStart + deltaFromStart
                        : sp.StoryEnd - (spVisEnd - issueEnd);
                    break;
                }
            }

            if (resolvedStoryStart >= containerStart && resolvedStoryEnd > resolvedStoryStart && resolvedStoryEnd <= containerEnd)
            {
                Word.Range candidate = containerRange.Duplicate;
                candidate.SetRange(resolvedStoryStart, resolvedStoryEnd);
                string candText = CleanWordControlChars(candidate.Text ?? string.Empty);
                string strippedExpected = StripInvisibleFormatChars(cleanExpected);
                if (string.Equals(candText, cleanExpected, StringComparison.Ordinal) ||
                    (!string.IsNullOrEmpty(strippedExpected) &&
                     string.Equals(StripInvisibleFormatChars(candText), strippedExpected, StringComparison.Ordinal)))
                {
                    return candidate;
                }

                // Micro-window probe (±4 story offsets) in case an adjacent field-end marker (U+0015) shifted by 1 position
                for (int shift = -4; shift <= 4; shift++)
                {
                    int pStart = resolvedStoryStart + shift;
                    int pEnd = pStart + issueLength;
                    if (pStart < containerStart || pEnd > containerEnd)
                        continue;

                    Word.Range probe = containerRange.Duplicate;
                    probe.SetRange(pStart, pEnd);
                    string probeCleaned = CleanWordControlChars(probe.Text ?? string.Empty);
                    if (string.Equals(probeCleaned, cleanExpected, StringComparison.Ordinal) ||
                        (!string.IsNullOrEmpty(strippedExpected) &&
                         string.Equals(StripInvisibleFormatChars(probeCleaned), strippedExpected, StringComparison.Ordinal)))
                    {
                        return probe;
                    }
                }
            }

            return null;
        }

        private static string StripInvisibleFormatChars(string text)
        {
            if (string.IsNullOrEmpty(text))
                return string.Empty;

            var sb = new System.Text.StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\u200B' || c == '\u200C' || c == '\u200D' || c == '\uFEFF' || c == '\u2060' || c == '\u00AD')
                    continue;
                sb.Append((c == '\u00A0' || c == '\u202F' || c == '\u2007') ? ' ' : c);
            }
            return sb.ToString();
        }

        private static string CleanWordControlChars(string text)
        {
            if (string.IsNullOrEmpty(text))
                return string.Empty;

            char[] chars = text.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                if (chars[i] == '\a' || chars[i] == '\r' || chars[i] == '\v' || chars[i] == '\f')
                {
                    chars[i] = ' ';
                }
            }
            return new string(chars);
        }

        /// <summary>
        /// Verifies whether at least one tracked issue range inside <c>[startOffset, endOffset]</c>
        /// still carries a live <see cref="Word.WdUnderline.wdUnderlineWavy"/> on screen.
        /// </summary>
        public bool HasLiveWavyUnderlineInSpan(Word.Document doc, int startOffset, int endOffset, int storySlotId = 0)
        {
            const int DriftWindow = 640;
            for (int i = 0; i < _trackedRanges.Count; i++)
            {
                var tracked = _trackedRanges[i];
                if (!ReferenceEquals(tracked.Document, doc) || tracked.StorySlotId != storySlotId)
                    continue;
                if (tracked.CachedEnd < startOffset - DriftWindow || tracked.CachedStart > endOffset + DriftWindow)
                    continue;

                try
                {
                    int rStart = tracked.Range.Start;
                    int rEnd = tracked.Range.End;
                    tracked.CachedStart = rStart;
                    tracked.CachedEnd = rEnd;
                    if (rStart >= startOffset && rStart < endOffset && rEnd <= endOffset &&
                        tracked.Range.Font.Underline == Word.WdUnderline.wdUnderlineWavy)
                    {
                        return true;
                    }
                }
                catch { }
            }
            return false;
        }

        private bool HasTrackedInSpan(Word.Document doc, int startOffset, int endOffset, int storySlotId = 0)
        {
            const int DriftWindow = 640;
            for (int i = 0; i < _trackedRanges.Count; i++)
            {
                var tracked = _trackedRanges[i];
                if (!ReferenceEquals(tracked.Document, doc) || tracked.StorySlotId != storySlotId)
                    continue;
                if (tracked.CachedEnd < startOffset - DriftWindow || tracked.CachedStart > endOffset + DriftWindow)
                    continue;

                try
                {
                    int rStart = tracked.Range.Start;
                    int rEnd = tracked.Range.End;
                    tracked.CachedStart = rStart;
                    tracked.CachedEnd = rEnd;
                    if (rStart >= startOffset && rStart < endOffset && rEnd <= endOffset)
                        return true;
                }
                catch { }
            }
            return false;
        }

        private void RestoreAndRemoveTrackedInSpan(Word.Document doc, int startOffset, int endOffset, int storySlotId = 0)
        {
            const int DriftWindow = 640;
            for (int i = _trackedRanges.Count - 1; i >= 0; i--)
            {
                var tracked = _trackedRanges[i];
                if (!ReferenceEquals(tracked.Document, doc) || tracked.StorySlotId != storySlotId)
                    continue;
                if (tracked.CachedEnd < startOffset - DriftWindow || tracked.CachedStart > endOffset + DriftWindow)
                    continue;

                try
                {
                    int rStart = tracked.Range.Start;
                    int rEnd = tracked.Range.End;
                    tracked.CachedStart = rStart;
                    tracked.CachedEnd = rEnd;
                    if (rStart >= startOffset && rStart < endOffset && rEnd <= endOffset)
                    {
                        if (tracked.Range.Font.Underline == Word.WdUnderline.wdUnderlineWavy)
                        {
                            tracked.Range.Font.Underline = tracked.OriginalUnderline;
                            tracked.Range.Font.UnderlineColor = tracked.OriginalUnderlineColor;
                        }
                        _trackedRanges.RemoveAt(i);
                    }
                }
                catch
                {
                    _trackedRanges.RemoveAt(i);
                }
            }
        }

        private static bool IsPreservedUserUnderlineStyle(Word.WdUnderline u) =>
            u == Word.WdUnderline.wdUnderlineSingle ||
            u == Word.WdUnderline.wdUnderlineDouble ||
            u == Word.WdUnderline.wdUnderlineThick ||
            u == Word.WdUnderline.wdUnderlineWords ||
            u == Word.WdUnderline.wdUnderlineDotted ||
            u == Word.WdUnderline.wdUnderlineDottedHeavy ||
            u == Word.WdUnderline.wdUnderlineDash ||
            u == Word.WdUnderline.wdUnderlineDashHeavy ||
            u == Word.WdUnderline.wdUnderlineDashLong ||
            u == Word.WdUnderline.wdUnderlineDashLongHeavy ||
            u == Word.WdUnderline.wdUnderlineDotDash ||
            u == Word.WdUnderline.wdUnderlineDotDashHeavy ||
            u == Word.WdUnderline.wdUnderlineDotDotDash ||
            u == Word.WdUnderline.wdUnderlineDotDotDashHeavy;

        private static void ForceClearWavyUnderlineOnRange(Word.Range range)
        {
            Word.WdUnderline cur = range.Font.Underline;
            if (cur == Word.WdUnderline.wdUnderlineNone)
            {
                // Force Word's C++ property setter to dirty & rewrite <w:rPr>/<w:pPr> when getter masked whitespace/sub-cluster wavy
                range.Font.Underline = Word.WdUnderline.wdUnderlineSingle;
            }
            range.Font.Underline = Word.WdUnderline.wdUnderlineNone;
            range.Font.UnderlineColor = Word.WdColor.wdColorAutomatic;
        }

        /// <summary>
        /// Clears any stray, inherited, or baked wavy underline (<c>wdUnderlineWavy</c>, <c>wdUnderlineWavyHeavy</c>, <c>wdUnderlineWavyDouble</c>)
        /// inside <paramref name="containerRange"/> using direct O(K log N) binary range subdivision + OpenXML whitespace/paragraph-mark
        /// verification (never relying on <c>Word.Find</c>, and never fooled by Word's <c>Range.Font.Underline == wdUnderlineNone</c>
        /// whitespace blind spot on wavy spaces <c>' '</c> or paragraph marks <c>'\r'</c>!), while 100% preserving
        /// <c>wdUnderlineSingle</c>, <c>wdUnderlineDouble</c>, and hyperlinks. Returns the number of wavy spans scrubbed.
        /// </summary>
        internal static int ScrubResidualWavyUnderlines(Word.Range containerRange)
        {
            if (containerRange == null)
                return 0;

            try
            {
                Word.WdUnderline u = containerRange.Font.Underline;
                if (u == Word.WdUnderline.wdUnderlineNone || IsPreservedUserUnderlineStyle(u))
                {
                    // Word COM masks whitespace-only (' ', '\t', NBSP) and paragraph-mark ('\r') <w:u w:val="wave"/> runs
                    // when reading multi-word Range.Font.Underline, returning 0 (None) or 1 (Single). Verify OpenXML before skipping!
                    if (!RangeContainsWavyUnderlineOpenXml(containerRange))
                        return 0;
                }
                else if (IsAnyWavyUnderlineStyle(u))
                {
                    ForceClearWavyUnderlineOnRange(containerRange);
                    if (!RangeContainsWavyUnderlineOpenXml(containerRange))
                        return 1;
                }

                int origStart = containerRange.Start;
                int origEnd = containerRange.End;
                if (origEnd <= origStart)
                    return 0;

                const int WindowStep = 4096;
                if ((origEnd - origStart) > WindowStep)
                {
                    int winTotal = 0;
                    for (int ws = origStart; ws < origEnd; ws += WindowStep)
                    {
                        int we = Math.Min(origEnd, ws + WindowStep);
                        if (we <= ws)
                            break;

                        try
                        {
                            Word.Range win = containerRange.Duplicate;
                            win.SetRange(ws, we);
                            Word.WdUnderline wu = win.Font.Underline;
                            if (wu == Word.WdUnderline.wdUnderlineNone || IsPreservedUserUnderlineStyle(wu))
                            {
                                if (!RangeContainsWavyUnderlineOpenXml(win))
                                    continue;
                            }
                            else if (IsAnyWavyUnderlineStyle(wu))
                            {
                                ForceClearWavyUnderlineOnRange(win);
                                if (!RangeContainsWavyUnderlineOpenXml(win))
                                {
                                    winTotal++;
                                    continue;
                                }
                            }

                            winTotal += ScrubMixedWindowByParagraphsDirect(win);
                        }
                        catch { }
                    }
                    return winTotal;
                }

                return ScrubMixedWindowByParagraphsDirect(containerRange);
            }
            catch
            {
                // Ignore locked/protected range errors
                return 0;
            }
        }

        private static int ScrubMixedWindowByParagraphsDirect(Word.Range scope)
        {
            int scrubbed = 0;
            Word.Paragraphs? paras = null;
            int pCount = 0;
            try
            {
                paras = scope.Paragraphs;
                pCount = paras?.Count ?? 0;
            }
            catch
            {
                paras = null;
                pCount = 0;
            }

            if (paras != null && pCount > 1)
            {
                int scopeStart = scope.Start;
                int scopeEnd = scope.End;
                int guard = 0;
                foreach (Word.Paragraph para in paras)
                {
                    if (guard++ >= 2048)
                        break;

                    try
                    {
                        Word.Range? pr = para.Range;
                        if (pr == null)
                            continue;

                        int ps = Math.Max(scopeStart, pr.Start);
                        int pe = Math.Min(scopeEnd, pr.End);
                        if (pe <= ps)
                            continue;

                        Word.Range sub = (ps == pr.Start && pe == pr.End) ? pr : pr.Duplicate;
                        if (ps != pr.Start || pe != pr.End)
                            sub.SetRange(ps, pe);

                        Word.WdUnderline pu = sub.Font.Underline;
                        if ((pu == Word.WdUnderline.wdUnderlineNone || IsPreservedUserUnderlineStyle(pu)) &&
                            !RangeContainsWavyUnderlineOpenXml(sub))
                        {
                            continue;
                        }

                        scrubbed += ScrubMixedParagraphBinaryDirect(sub);
                    }
                    catch { }
                }
                return scrubbed;
            }

            return ScrubMixedParagraphBinaryDirect(scope);
        }

        private static int ScrubMixedParagraphBinaryDirect(Word.Range paraRange)
        {
            int pStart = paraRange.Start;
            int pEnd = paraRange.End;
            if (pEnd <= pStart)
                return 0;

            int bodyEnd = pEnd;
            bool hasStandaloneParaMark = false;
            try
            {
                string raw = paraRange.Text ?? string.Empty;
                if (raw.EndsWith("\r\a", StringComparison.Ordinal) && (pEnd - pStart) > 1)
                {
                    bodyEnd = pEnd - 1;
                }
                else if (raw.EndsWith("\a", StringComparison.Ordinal) && (pEnd - pStart) > 1)
                {
                    bodyEnd = pEnd - 1;
                }
                else if (raw.EndsWith("\r", StringComparison.Ordinal) && (pEnd - pStart) >= 1)
                {
                    hasStandaloneParaMark = true;
                    if ((pEnd - pStart) > 1)
                    {
                        bodyEnd = pEnd - 1;
                    }
                }
            }
            catch { }

            var clearedIntervals = new List<(int Start, int End)>(8);

            // 1. Scrub paragraph mark '\r' (<w:pPr><w:rPr><w:u w:val="wave"/></w:rPr></w:pPr>) on non-table paragraphs
            //    so pressing Enter or typing at the end of the paragraph never inherits a saved wavy underline!
            if (hasStandaloneParaMark && pEnd > pStart)
            {
                try
                {
                    Word.Range pmRange = paraRange.Duplicate;
                    pmRange.SetRange(pEnd - 1, pEnd);
                    Word.WdUnderline pmu = pmRange.Font.Underline;
                    if (IsAnyWavyUnderlineStyle(pmu) ||
                        (!IsPreservedUserUnderlineStyle(pmu) && RangeContainsWavyUnderlineOpenXml(pmRange)))
                    {
                        ForceClearWavyUnderlineOnRange(pmRange);
                        clearedIntervals.Add((pEnd - 1, pEnd));
                    }
                }
                catch { }

                if (bodyEnd <= pStart || (pEnd - pStart) == 1)
                {
                    return CountMergedIntervals(clearedIntervals);
                }
            }

            if (bodyEnd <= pStart)
                return CountMergedIntervals(clearedIntervals);

            Word.Range body = paraRange.Duplicate;
            body.SetRange(pStart, bodyEnd);
            Word.WdUnderline bodyUl = body.Font.Underline;

            // 2. Fast snap-aware zero-gap binary subdivision for non-whitespace wavy runs
            if (IsAnyWavyUnderlineStyle(bodyUl))
            {
                ForceClearWavyUnderlineOnRange(body);
                clearedIntervals.Add((pStart, bodyEnd));
            }
            else if (bodyUl != Word.WdUnderline.wdUnderlineNone && !IsPreservedUserUnderlineStyle(bodyUl))
            {
                var stack = new Stack<(int Start, int End)>(32);
                stack.Push((pStart, bodyEnd));
                Word.Range probe = paraRange.Duplicate;
                int guard = 0;

                while (stack.Count > 0 && guard++ < 4096)
                {
                    var (s, e) = stack.Pop();
                    if (e <= s)
                        continue;

                    try
                    {
                        probe.SetRange(s, e);
                        Word.WdUnderline u = probe.Font.Underline;
                        if (u == Word.WdUnderline.wdUnderlineNone || IsPreservedUserUnderlineStyle(u))
                            continue;

                        if (IsAnyWavyUnderlineStyle(u))
                        {
                            int cs = probe.Start;
                            int ce = probe.End;
                            ForceClearWavyUnderlineOnRange(probe);
                            clearedIntervals.Add((cs, ce));
                            continue;
                        }

                        int len = e - s;
                        if (len <= 1)
                        {
                            // Single UTF-16 position snapped to an indivisible syllable cluster containing mixed underline runs:
                            // check OpenXML <w:u w:val="wave|wavyHeavy|wavyDouble"/> so heading <w:u w:val="single"/> is never touched.
                            if (RangeContainsWavyUnderlineOpenXml(probe))
                            {
                                int cs = probe.Start;
                                int ce = probe.End;
                                ForceClearWavyUnderlineOnRange(probe);
                                clearedIntervals.Add((cs, ce));
                            }
                            continue;
                        }

                        // Snap-aware zero-gap midpoint split:
                        // In Word COM, SetRange(s, mid) when mid lands inside a multi-codepoint Myanmar syllable cluster
                        // (e.g. 'တွင်' or 'မည့်') snaps probe.End backward to clusterStart, while SetRange(mid, e) snaps
                        // probe.Start forward to clusterEnd — which would drop that 1 syllable if both used raw 'mid'!
                        // Using snappedMid = probe.End guarantees [s, snappedMid) U [snappedMid, e) covers 100% of [s, e) with 0 gap.
                        int mid = s + (len / 2);
                        probe.SetRange(s, mid);
                        int snappedMid = probe.End;

                        if (snappedMid > s && snappedMid < e)
                        {
                            stack.Push((snappedMid, e));
                            stack.Push((s, snappedMid));
                            continue;
                        }

                        if (snappedMid <= s)
                        {
                            int clusterEnd = -1;
                            int maxProbeEnd = Math.Min(e, s + 16);
                            for (int stepEnd = mid + 1; stepEnd <= maxProbeEnd; stepEnd++)
                            {
                                probe.SetRange(s, stepEnd);
                                if (probe.End > s)
                                {
                                    clusterEnd = probe.End;
                                    break;
                                }
                            }

                            if (clusterEnd > s && clusterEnd < e)
                            {
                                stack.Push((clusterEnd, e));
                                stack.Push((s, clusterEnd));
                                continue;
                            }
                        }

                        // [s, e) itself is a single indivisible syllable cluster (such as 'မည့်' with wavy only on '့'):
                        probe.SetRange(s, e);
                        if (IsAnyWavyUnderlineStyle(probe.Font.Underline) || RangeContainsWavyUnderlineOpenXml(probe))
                        {
                            int cs = probe.Start;
                            int ce = probe.End;
                            ForceClearWavyUnderlineOnRange(probe);
                            clearedIntervals.Add((cs, ce));
                        }
                    }
                    catch { }
                }
            }

            // 3. Whitespace & OpenXML Zero-Survivor Sweep:
            //    Catches wavy spaces (' ', '\t', NBSP) where body.Font.Underline falsely returned 0 (wdUnderlineNone) or 1 (wdUnderlineSingle),
            //    plus any sub-cluster or field-shifted <w:u w:val="wave"/> runs!
            try
            {
                if (RangeContainsWavyUnderlineOpenXml(body))
                {
                    ScrubWhitespaceWavyRunsInBody(body, pStart, bodyEnd, clearedIntervals);
                }

                if (RangeContainsWavyUnderlineOpenXml(body))
                {
                    ScrubRemainingWavyByOpenXmlBinary(body, pStart, bodyEnd, clearedIntervals);
                }

                if (RangeContainsWavyUnderlineOpenXml(body))
                {
                    SweepRemainingWavyViaWordsAndCharacters(body, clearedIntervals);
                }
            }
            catch { }

            return CountMergedIntervals(clearedIntervals);
        }

        private static void ScrubWhitespaceWavyRunsInBody(
            Word.Range body,
            int pStart,
            int bodyEnd,
            List<(int Start, int End)> clearedIntervals)
        {
            string bodyText;
            try { bodyText = body.Text ?? string.Empty; }
            catch { return; }

            if (bodyText.Length == 0 || bodyText.Length != (bodyEnd - pStart))
                return;

            Word.Range wsProbe = body.Duplicate;
            int k = 0;
            while (k < bodyText.Length)
            {
                if (!char.IsWhiteSpace(bodyText[k]))
                {
                    k++;
                    continue;
                }

                int wsStart = k;
                while (k < bodyText.Length && char.IsWhiteSpace(bodyText[k]))
                {
                    k++;
                }

                int absStart = pStart + wsStart;
                int absEnd = pStart + k;
                try
                {
                    wsProbe.SetRange(absStart, absEnd);
                    Word.WdUnderline wsu = wsProbe.Font.Underline;
                    if (IsAnyWavyUnderlineStyle(wsu))
                    {
                        ForceClearWavyUnderlineOnRange(wsProbe);
                        clearedIntervals.Add((absStart, absEnd));
                    }
                    else if (!IsPreservedUserUnderlineStyle(wsu) &&
                             ((int)wsu == 9999999 || RangeContainsWavyUnderlineOpenXml(wsProbe)))
                    {
                        for (int pos = absStart; pos < absEnd; pos++)
                        {
                            wsProbe.SetRange(pos, pos + 1);
                            Word.WdUnderline cu = wsProbe.Font.Underline;
                            if (IsAnyWavyUnderlineStyle(cu) ||
                                (!IsPreservedUserUnderlineStyle(cu) && RangeContainsWavyUnderlineOpenXml(wsProbe)))
                            {
                                ForceClearWavyUnderlineOnRange(wsProbe);
                                clearedIntervals.Add((pos, pos + 1));
                            }
                        }
                    }
                }
                catch { }
            }
        }

        private static void ScrubRemainingWavyByOpenXmlBinary(
            Word.Range body,
            int pStart,
            int bodyEnd,
            List<(int Start, int End)> clearedIntervals)
        {
            var xmlStack = new Stack<(int Start, int End)>(32);
            xmlStack.Push((pStart, bodyEnd));
            Word.Range probe = body.Duplicate;
            int xmlGuard = 0;

            while (xmlStack.Count > 0 && xmlGuard++ < 512)
            {
                var (s, e) = xmlStack.Pop();
                if (e <= s)
                    continue;

                try
                {
                    probe.SetRange(s, e);
                    Word.WdUnderline u = probe.Font.Underline;
                    if (IsAnyWavyUnderlineStyle(u))
                    {
                        int cs = probe.Start;
                        int ce = probe.End;
                        ForceClearWavyUnderlineOnRange(probe);
                        clearedIntervals.Add((cs, ce));
                        continue;
                    }

                    if (!RangeContainsWavyUnderlineOpenXml(probe))
                        continue;

                    int len = e - s;
                    if (len <= 1)
                    {
                        if (!IsPreservedUserUnderlineStyle(u))
                        {
                            int cs = probe.Start;
                            int ce = probe.End;
                            ForceClearWavyUnderlineOnRange(probe);
                            clearedIntervals.Add((cs, ce));
                        }
                        continue;
                    }

                    int mid = s + (len / 2);
                    probe.SetRange(s, mid);
                    int snappedMid = probe.End;

                    if (snappedMid > s && snappedMid < e)
                    {
                        xmlStack.Push((snappedMid, e));
                        xmlStack.Push((s, snappedMid));
                        continue;
                    }

                    if (snappedMid <= s)
                    {
                        int clusterEnd = -1;
                        int maxProbeEnd = Math.Min(e, s + 16);
                        for (int stepEnd = mid + 1; stepEnd <= maxProbeEnd; stepEnd++)
                        {
                            probe.SetRange(s, stepEnd);
                            if (probe.End > s)
                            {
                                clusterEnd = probe.End;
                                break;
                            }
                        }

                        if (clusterEnd > s && clusterEnd < e)
                        {
                            xmlStack.Push((clusterEnd, e));
                            xmlStack.Push((s, clusterEnd));
                            continue;
                        }
                    }

                    probe.SetRange(s, e);
                    if (!IsPreservedUserUnderlineStyle(probe.Font.Underline) && RangeContainsWavyUnderlineOpenXml(probe))
                    {
                        int cs = probe.Start;
                        int ce = probe.End;
                        ForceClearWavyUnderlineOnRange(probe);
                        clearedIntervals.Add((cs, ce));
                    }
                }
                catch { }
            }
        }

        private static void SweepRemainingWavyViaWordsAndCharacters(
            Word.Range body,
            List<(int Start, int End)> clearedIntervals)
        {
            Word.Words? words = null;
            try { words = body.Words; } catch { return; }
            if (words == null)
                return;

            int wGuard = 0;
            foreach (Word.Range wr in words)
            {
                if (wGuard++ >= 2048)
                    break;

                try
                {
                    Word.WdUnderline wu = wr.Font.Underline;
                    if (wu == Word.WdUnderline.wdUnderlineNone || IsPreservedUserUnderlineStyle(wu))
                        continue;

                    if (IsAnyWavyUnderlineStyle(wu))
                    {
                        int ws = wr.Start;
                        int we = wr.End;
                        wr.Font.Underline = Word.WdUnderline.wdUnderlineNone;
                        wr.Font.UnderlineColor = Word.WdColor.wdColorAutomatic;
                        clearedIntervals.Add((ws, we));
                        continue;
                    }

                    if (!RangeContainsWavyUnderlineOpenXml(wr))
                        continue;

                    Word.Characters? chars = null;
                    try { chars = wr.Characters; } catch { }
                    if (chars == null)
                        continue;

                    int cGuard = 0;
                    foreach (Word.Range cr in chars)
                    {
                        if (cGuard++ >= 320)
                            break;

                        try
                        {
                            Word.WdUnderline cu = cr.Font.Underline;
                            if (IsAnyWavyUnderlineStyle(cu) ||
                                (cu != Word.WdUnderline.wdUnderlineNone &&
                                 !IsPreservedUserUnderlineStyle(cu) &&
                                 RangeContainsWavyUnderlineOpenXml(cr)))
                            {
                                int cs = cr.Start;
                                int ce = cr.End;
                                cr.Font.Underline = Word.WdUnderline.wdUnderlineNone;
                                cr.Font.UnderlineColor = Word.WdColor.wdColorAutomatic;
                                clearedIntervals.Add((cs, ce));
                            }
                        }
                        catch { }
                    }
                }
                catch { }
            }
        }

        private static bool RangeContainsWavyUnderlineOpenXml(Word.Range range)
        {
            try
            {
                string xml = range.WordOpenXML ?? string.Empty;
                if (xml.Length == 0)
                    return false;

                return xml.IndexOf("w:val=\"wave\"", StringComparison.OrdinalIgnoreCase) >= 0 ||
                       xml.IndexOf("w:val=\"wavyHeavy\"", StringComparison.OrdinalIgnoreCase) >= 0 ||
                       xml.IndexOf("w:val=\"wavyDouble\"", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch
            {
                return false;
            }
        }

        private static int CountMergedIntervals(List<(int Start, int End)> intervals)
        {
            if (intervals.Count <= 1)
                return intervals.Count;

            intervals.Sort((a, b) => a.Start.CompareTo(b.Start));
            int merged = 1;
            int curEnd = intervals[0].End;
            for (int i = 1; i < intervals.Count; i++)
            {
                if (intervals[i].Start <= curEnd + 1)
                {
                    if (intervals[i].End > curEnd)
                        curEnd = intervals[i].End;
                }
                else
                {
                    merged++;
                    curEnd = intervals[i].End;
                }
            }
            return merged;
        }

        private static bool ContainsMyanmarCharacters(string text)
        {
            for (int i = 0; i < text.Length; i++)
            {
                if (MyanmarProofingSpanExtractor.IsMyanmarScriptCodePoint(text[i]))
                    return true;
            }
            return false;
        }

        private bool TryBeginOwnUndoRecord(string label, out Word.UndoRecord? undoRecord)
        {
            undoRecord = null;
            try
            {
                undoRecord = _app.UndoRecord;
                if (undoRecord != null && !undoRecord.IsRecordingCustomRecord)
                {
                    undoRecord.StartCustomRecord(label);
                    return true;
                }
            }
            catch
            {
                // Ignore if Word is inside an internal modal or nested undo operation
            }
            return false;
        }

        private static void EndOwnUndoRecord(Word.UndoRecord? undoRecord, bool startedOwnUndo)
        {
            if (!startedOwnUndo || undoRecord == null)
                return;

            try
            {
                if (undoRecord.IsRecordingCustomRecord)
                {
                    undoRecord.EndCustomRecord();
                }
            }
            catch
            {
                // Ignore
            }
        }

        private static void EndOwnUndoAndPreserveSaved(Word.UndoRecord? undoRecord, bool startedOwnUndo, Word.Document doc, bool wasSaved)
        {
            try
            {
                if (startedOwnUndo && undoRecord != null && undoRecord.IsRecordingCustomRecord)
                {
                    undoRecord.EndCustomRecord();
                }
                if (wasSaved)
                {
                    doc.Saved = true;
                }
            }
            catch
            {
                // Ignore
            }
        }

        public void Dispose()
        {
            try
            {
                _postSaveRestoreTimer.Stop();
                _pendingRestoreDoc = null;

                // Strip all temporary proofing wavy underlines across any still-open documents
                // if the add-in is disabled/disconnected while Word remains open.
                var distinctDocs = new List<Word.Document>();
                for (int i = 0; i < _trackedRanges.Count; i++)
                {
                    Word.Document? doc = _trackedRanges[i].Document;
                    if (doc != null && !distinctDocs.Any(d => ReferenceEquals(d, doc)))
                    {
                        distinctDocs.Add(doc);
                    }
                }

                for (int i = 0; i < distinctDocs.Count; i++)
                {
                    try
                    {
                        StripAllProofingUnderlines(distinctDocs[i], clearTrackingList: true);
                    }
                    catch { }
                }

                _trackedRanges.Clear();
                _documentsWithAppliedWavy.Clear();
                _noProofAppliedSpans.Clear();
            }
            catch
            {
                // Ignore disconnect COM teardown exceptions
            }
            finally
            {
                _postSaveRestoreTimer.Dispose();
            }
        }
    }
}
