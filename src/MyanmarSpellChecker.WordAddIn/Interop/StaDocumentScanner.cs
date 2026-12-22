using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using MyanmarSpellChecker.Core.Localization;
using MyanmarSpellChecker.Core.Models;
using MyanmarSpellChecker.Core.Nlp;
using MyanmarSpellChecker.Core.Official;
using MyanmarSpellChecker.Core.Performance;
using MyanmarSpellChecker.Core.Typography;
using Word = Microsoft.Office.Interop.Word;
using WinFormsTimer = System.Windows.Forms.Timer;

namespace MyanmarSpellChecker.WordAddIn.Interop
{
    public sealed class WordScanOutcomeMetadata
    {
        public bool IsEcoActive { get; set; }
        public bool WasPartialAutoScan { get; set; }
        public bool WasIssueCapReached { get; set; }
        public bool WasCancelled { get; set; }
        public int ScannedParagraphCount { get; set; }
        public int TotalDocumentChars { get; set; }
        public int HiddenZeroWidthCount { get; set; }
    }

    /// <summary>
    /// Coordinates STA-safe, non-blocking extraction of Word text across Main Body, Word Tables, and Headers/Footers (StoryRanges),
    /// runs multi-core NLP &amp; DocumentQualityAnalyzer asynchronously on background threads with generation cancellation,
    /// and binds results to live Word.Range objects in wall-clock-budgeted STA chunks so Word never freezes on 500+ page documents.
    /// </summary>
    public sealed class StaDocumentScanner : IDisposable
    {
        private const int ImmediateUnderlineParagraphThreshold = 8;
        private const int UnderlineParagraphsPerChunk = 10;
        private const int MaxSnapshotChunkWallMs = 8;
        private const int MaxUnderlineChunkWallMs = 8;
        private const int MaxStoryChainHops = 256;
        private const int MaxShapesPerFullScan = 300;
        private const int LargeDocTargetedPasteThresholdChars = 8_000;
        private const int MaxDirtyRangeParagraphs = 80;

        private static readonly Word.WdStoryType[] TargetStoryTypes =
        {
            Word.WdStoryType.wdMainTextStory,
            Word.WdStoryType.wdFootnotesStory,
            Word.WdStoryType.wdEndnotesStory,
            Word.WdStoryType.wdPrimaryHeaderStory,
            Word.WdStoryType.wdFirstPageHeaderStory,
            Word.WdStoryType.wdEvenPagesHeaderStory,
            Word.WdStoryType.wdPrimaryFooterStory,
            Word.WdStoryType.wdFirstPageFooterStory,
            Word.WdStoryType.wdEvenPagesFooterStory,
            Word.WdStoryType.wdTextFrameStory
        };

        private sealed class ParagraphSnapshot
        {
            public Word.WdStoryType StoryType { get; set; } = Word.WdStoryType.wdMainTextStory;
            public int StorySlotId { get; set; }
            public Word.Range? StoryContainerRange { get; set; }
            public string StoryName { get; set; } = string.Empty;
            public int ParagraphIndex { get; set; }
            public Word.Range? ParagraphRange { get; set; }
            public int StartOffset { get; set; }
            public int EndOffset { get; set; }
            public string RawText { get; set; } = string.Empty;
            public bool NeedsNlpCheck { get; set; } = true;
        }

        private sealed class PendingSnapshotCollectionJob
        {
            public int Generation { get; set; }
            public Word.Document Document { get; set; } = null!;
            public int CaretFocusOffset { get; set; }
            public int TotalDocumentChars { get; set; }
            public bool AllowSmartPartialAutoScan { get; set; }
            public bool CheckedSmartPartial { get; set; }
            public List<ParagraphSnapshot> Snapshots { get; } = new List<ParagraphSnapshot>(256);
            public List<Word.Range> VisitedContainerRanges { get; } = new List<Word.Range>(16);
            public List<(int SlotId, Word.WdStoryType StoryType, Word.Range ContainerRange)> CollectedContainers { get; } =
                new List<(int SlotId, Word.WdStoryType StoryType, Word.Range ContainerRange)>(16);
            public int NextDynamicSlotId { get; set; } = 3;
            public int CurrentStorySlotId { get; set; }
            public bool CurrentContainerIsShape { get; set; }
            public int StoryTypeIndex { get; set; }
            public int StoryHopCount { get; set; }
            public Word.Range? CurrentStoryRange { get; set; }
            public int CurrentStoryStartOffset { get; set; }
            public int CurrentStoryEndOffset { get; set; }
            public int CurrentBlockCursorOffset { get; set; }
            public int LastCollectedParaEndOffset { get; set; } = -1;
            public int RunningParagraphNumber { get; set; } = 1;
            public bool BlockWindowModeInitialized { get; set; }
            public bool ShapesEnumerated { get; set; }
            public List<Word.Range> PendingShapeTextRanges { get; } = new List<Word.Range>();
            public int PendingShapeIndex { get; set; }
        }

        private sealed class PendingFullUnderlineJob
        {
            public int Generation { get; set; }
            public Word.Document Document { get; set; } = null!;
            public List<(ParagraphSnapshot Snap, List<ProofingIssue> Issues)> Analyzed { get; set; } = null!;
            public int[] ProcessingOrder { get; set; } = Array.Empty<int>();
            public List<DocumentProofingItem>?[] BoundByParagraph { get; set; } = Array.Empty<List<DocumentProofingItem>?>();
            public DocumentQualityReport QualityReport { get; set; } = null!;
            public Dictionary<long, string> DoneMap { get; set; } = null!;
            public Dictionary<int, Word.Range> StoryBaseRangesBySlot { get; } = new Dictionary<int, Word.Range>();
            public List<(int SlotId, Word.WdStoryType StoryType, Word.Range ContainerRange)> CollectedContainers { get; set; } =
                new List<(int SlotId, Word.WdStoryType StoryType, Word.Range ContainerRange)>();
            public bool DocHadZeroUnderlinesAtStart { get; set; }
            public int VisualUnderlineCap { get; set; } = SafeUnderlineManager.MaxLiveWavyUnderlinesPerDocument;
            public WordScanOutcomeMetadata OutcomeMetadata { get; set; } = new WordScanOutcomeMetadata();
            public int NextOrderCursor { get; set; }
        }

        private readonly Word.Application _app;
        private readonly MyanmarProofingEngine _engine;
        private readonly SafeUnderlineManager _underlineManager;
        private readonly Control _staMarshaller;
        private readonly WinFormsTimer _debounceTimer;
        private readonly WinFormsTimer _pasteDebounceTimer;
        private readonly WinFormsTimer _deferredFullScanTimer;
        private readonly WinFormsTimer _liveTypingWatchTimer;
        private readonly WinFormsTimer _snapshotChunkTimer;
        private readonly WinFormsTimer _underlineChunkTimer;

        private int _scanGeneration;
        private int _activeBackgroundNlpGeneration;
        private PendingSnapshotCollectionJob? _activeSnapshotJob;
        private PendingFullUnderlineJob? _activeUnderlineJob;

        private Word.Document? _watchedDoc;
        private int _watchedDocLength = -1;
        private int _watchedActiveParaStart = -1;
        private int _lastScannedDocLength = -1;
        private int _lastObservedSelectionStart;
        private int _lastObservedSelectionEnd;
        private int _pendingDirtyMinOffset = -1;
        private int _pendingDirtyMaxOffset = -1;
        private string _watchedActiveParaText = string.Empty;
        private bool _hasPendingTypingChanges;
        private bool _hasPendingMultiParagraphPaste;
        private bool _hadMultiCharSelection;

        private readonly Dictionary<Word.Document, List<DocumentProofingItem>> _documentIssuesCache =
            new Dictionary<Word.Document, List<DocumentProofingItem>>();
        private readonly Dictionary<Word.Document, Dictionary<long, string>> _lastParagraphTextByStart =
            new Dictionary<Word.Document, Dictionary<long, string>>();
        private readonly Dictionary<Word.Document, List<(int SlotId, Word.WdStoryType StoryType, Word.Range ContainerRange)>> _storyContainersByDoc =
            new Dictionary<Word.Document, List<(int SlotId, Word.WdStoryType StoryType, Word.Range ContainerRange)>>();
        private readonly Dictionary<Word.Document, DocumentQualityReport> _documentQualityCache =
            new Dictionary<Word.Document, DocumentQualityReport>();
        private readonly Dictionary<Word.Document, WordScanOutcomeMetadata> _documentScanMeta =
            new Dictionary<Word.Document, WordScanOutcomeMetadata>();
        private readonly Dictionary<Word.Document, (int SlotId, int MinStart, int MaxEnd)> _selectionScopeByDoc =
            new Dictionary<Word.Document, (int SlotId, int MinStart, int MaxEnd)>();
        private bool _lastEcoActive;

        public bool IsLiveAutoScanEnabled { get; set; } = true;
        public bool HasPendingTypingChanges => _hasPendingTypingChanges;
        public bool IsEcoActive => _lastEcoActive;

        public event Action<Word.Document>? ScanStarted;
        public event Action<int, string>? ScanProgressChanged;
        public event Action<bool>? EcoActiveChanged;
        public event Action<Word.Document, IReadOnlyList<DocumentProofingItem>>? ScanViewportPreviewReady;
        public event Action<Word.Document, IReadOnlyList<DocumentProofingItem>>? ScanCompleted;
        public event Action? UserTypingDetected;

        public StaDocumentScanner(
            Word.Application app,
            MyanmarProofingEngine engine,
            SafeUnderlineManager underlineManager)
        {
            _app = app ?? throw new ArgumentNullException(nameof(app));
            _engine = engine ?? throw new ArgumentNullException(nameof(engine));
            _underlineManager = underlineManager ?? throw new ArgumentNullException(nameof(underlineManager));

            _staMarshaller = new Control();
            IntPtr _ = _staMarshaller.Handle;

            _debounceTimer = new WinFormsTimer { Interval = 950 };
            _debounceTimer.Tick += OnDebounceTimerTick;

            // Fast paste / bulk-change debounce (~220ms): underlines newly pasted paragraphs almost instantaneously.
            _pasteDebounceTimer = new WinFormsTimer { Interval = 220 };
            _pasteDebounceTimer.Tick += OnPasteDebounceTimerTick;

            // Deferred post-open timer so Word finishes laying out newly opened pages & CustomTaskPane before scan begins.
            _deferredFullScanTimer = new WinFormsTimer { Interval = 480 };
            _deferredFullScanTimer.Tick += OnDeferredFullScanTimerTick;

            // Time-budgeted STA paragraph snapshot collector (<= 8ms per 24ms tick) so WM_PAINT and layout run freely.
            _snapshotChunkTimer = new WinFormsTimer { Interval = 24 };
            _snapshotChunkTimer.Tick += OnSnapshotChunkTimerTick;

            // Wall-clock-budgeted STA underline pump (<= 8ms per 28ms UI slice) so Word stays 60 FPS responsive.
            _underlineChunkTimer = new WinFormsTimer { Interval = 28 };
            _underlineChunkTimer.Tick += OnUnderlineChunkTimerTick;

            // Live keystroke idle watcher: observes O(1) document end + active paragraph text without O(Doc) Paragraphs.Count.
            _liveTypingWatchTimer = new WinFormsTimer { Interval = 950 };
            _liveTypingWatchTimer.Tick += OnLiveTypingWatchTick;

            TryInitializeWatchedDocumentBaseline();
            _liveTypingWatchTimer.Start();
        }

        public bool IsSelectionScopeActive(Word.Document? doc) =>
            doc != null && _selectionScopeByDoc.ContainsKey(doc);

        public void ClearSelectionScope(Word.Document? doc)
        {
            if (doc != null)
            {
                _selectionScopeByDoc.Remove(doc);
            }
        }

        public IReadOnlyList<DocumentProofingItem> GetCachedIssues(Word.Document? doc)
        {
            if (doc != null && _documentIssuesCache.TryGetValue(doc, out var list))
            {
                if (_selectionScopeByDoc.TryGetValue(doc, out var scope))
                {
                    return list
                        .Where(i => !i.IsResolved &&
                                    i.StorySlotId == scope.SlotId &&
                                    i.CachedEnd >= scope.MinStart &&
                                    i.CachedStart <= scope.MaxEnd)
                        .ToList();
                }

                return list.Where(i => !i.IsResolved).ToList();
            }
            return Array.Empty<DocumentProofingItem>();
        }

        /// <summary>
        /// Zero-allocation access to the underlying issue cache for high-frequency cursor hit-testing.
        /// Callers must skip items with <c>IsResolved == true</c>.
        /// </summary>
        public IReadOnlyList<DocumentProofingItem> GetCachedIssuesRaw(Word.Document? doc)
        {
            if (doc != null && _documentIssuesCache.TryGetValue(doc, out var list))
            {
                return list;
            }
            return Array.Empty<DocumentProofingItem>();
        }

        public DocumentQualityReport? GetCachedQualityReport(Word.Document? doc)
        {
            if (doc != null && _documentQualityCache.TryGetValue(doc, out var report))
            {
                return report;
            }
            return null;
        }

        public WordScanOutcomeMetadata? GetLastScanMetadata(Word.Document? doc)
        {
            if (doc != null && _documentScanMeta.TryGetValue(doc, out var meta))
            {
                return meta;
            }
            return null;
        }

        public void RefreshEcoActiveStateForActiveDocument()
        {
            try
            {
                Word.Document? doc = _app.ActiveDocument;
                int charLen = doc != null ? doc.Content.End : 0;
                var budgets = EcoPerformanceGovernor.ComputeBudgets(EcoPerformanceGovernor.IsLargeWordDocument(0, charLen));
                UpdateEcoActiveState(budgets.IsEcoActive);
            }
            catch
            {
                var budgets = EcoPerformanceGovernor.ComputeBudgets(isLargeFile: false);
                UpdateEcoActiveState(budgets.IsEcoActive);
            }
        }

        private void UpdateEcoActiveState(bool ecoActive)
        {
            if (_lastEcoActive != ecoActive)
            {
                _lastEcoActive = ecoActive;
                EcoActiveChanged?.Invoke(ecoActive);
            }
            int targetInterval = ecoActive ? 1350 : 950;
            if (_liveTypingWatchTimer.Interval != targetInterval)
            {
                _liveTypingWatchTimer.Interval = targetInterval;
            }
        }

        public void CancelUserScan()
        {
            Interlocked.Increment(ref _scanGeneration);
            CancelActiveJobs();
            try
            {
                Word.Document? doc = _app.ActiveDocument;
                if (doc != null)
                {
                    _documentScanMeta[doc] = new WordScanOutcomeMetadata
                    {
                        IsEcoActive = _lastEcoActive,
                        WasCancelled = true
                    };
                    ScanCompleted?.Invoke(doc, GetCachedIssues(doc));
                }
            }
            catch { }
        }

        public void ClearCachedIssues(Word.Document? doc)
        {
            Interlocked.Increment(ref _scanGeneration);
            CancelActiveJobs();
            if (doc != null)
            {
                _documentIssuesCache.Remove(doc);
                _lastParagraphTextByStart.Remove(doc);
                _storyContainersByDoc.Remove(doc);
                _documentQualityCache.Remove(doc);
                _documentScanMeta.Remove(doc);
                _selectionScopeByDoc.Remove(doc);
                ScanCompleted?.Invoke(doc, Array.Empty<DocumentProofingItem>());
            }
        }

        public void InvalidateParagraphCache(Word.Document? doc, bool resetNoProofCache = false)
        {
            if (doc != null)
            {
                _lastParagraphTextByStart.Remove(doc);
                _documentQualityCache.Remove(doc);
                if (resetNoProofCache)
                {
                    _underlineManager.ResetNoProofCacheForDocument(doc);
                }
            }
        }

        /// <summary>
        /// Immediately shields all Myanmar text spans (including glued mixed-script tokens like <c>ကြိုတင်မှာဝယ်မှု(Presales)တွင်</c>)
        /// across all stories &amp; shapes in <paramref name="doc"/> from Word's built-in English spellcheck red squiggles
        /// (used by 1-Click Remove, Hide Wavy Underlines, and Clear Marks so zero false red underlines remain on Burmese text).
        /// </summary>
        public void SuppressBuiltInEnglishSquigglesInDocumentOnce(Word.Document? doc)
        {
            if (doc == null)
                return;

            try
            {
                _underlineManager.ResetNoProofCacheForDocument(doc);
                bool anyChanged = false;
                var sw = Stopwatch.StartNew();

                _underlineManager.ExecuteInSharedProofingBatch(doc, () =>
                {
                    int slotId = 0;
                    foreach (Word.Range scope in WordDocumentToolkitService.EnumerateDocumentStories(doc))
                    {
                        if (sw.ElapsedMilliseconds >= 85)
                            break;

                        int curSlot = slotId++;
                        string scopeText;
                        try { scopeText = CleanWordControlChars(scope.Text ?? string.Empty); }
                        catch { continue; }

                        if (string.IsNullOrWhiteSpace(scopeText))
                            continue;

                        MyanmarProofingSpanExtractor.ClassifyMyanmarAndLatinPresence(scopeText, out bool hasMm, out bool hasLat);
                        if (!hasMm)
                            continue;

                        if (!hasLat)
                        {
                            try
                            {
                                if (_underlineManager.SuppressBuiltInEnglishSquigglesOnRangeOnce(doc, scope, curSlot, scope.Start, Math.Max(scope.Start + 1, scope.End)))
                                    anyChanged = true;
                            }
                            catch { }
                            continue;
                        }

                        Word.Paragraphs? paras = null;
                        try { paras = scope.Paragraphs; } catch { }
                        if (paras == null)
                            continue;

                        int idx = 0;
                        foreach (Word.Paragraph p in paras)
                        {
                            if (++idx > 450 || sw.ElapsedMilliseconds >= 85)
                                break;

                            try
                            {
                                Word.Range pr = p.Range;
                                string txt = CleanWordControlChars(pr.Text ?? string.Empty);
                                if (string.IsNullOrWhiteSpace(txt))
                                    continue;

                                if (_underlineManager.SuppressBuiltInEnglishSquigglesOnMyanmarText(doc, pr, txt, curSlot, pr.Start, pr.End))
                                    anyChanged = true;
                            }
                            catch { }
                        }
                    }

                    if (_underlineManager.SilenceBuiltInWordProofingErrorsOnMyanmarTokens(doc))
                        anyChanged = true;
                });

                if (anyChanged)
                {
                    _underlineManager.RefreshScreenAfterNoProofUpdate(doc);
                }
            }
            catch { }
        }

        public void PurgeDocument(Word.Document? doc)
        {
            if (doc == null)
                return;

            if ((_activeSnapshotJob != null && ReferenceEquals(_activeSnapshotJob.Document, doc)) ||
                (_activeUnderlineJob != null && ReferenceEquals(_activeUnderlineJob.Document, doc)))
            {
                Interlocked.Increment(ref _scanGeneration);
                CancelActiveJobs();
            }

            if (ReferenceEquals(_watchedDoc, doc))
            {
                _watchedDoc = null;
                _watchedDocLength = -1;
                _watchedActiveParaStart = -1;
                _lastObservedSelectionStart = 0;
                _lastObservedSelectionEnd = 0;
                _pendingDirtyMinOffset = -1;
                _pendingDirtyMaxOffset = -1;
                _watchedActiveParaText = string.Empty;
                _hasPendingTypingChanges = false;
                _hasPendingMultiParagraphPaste = false;
                _hadMultiCharSelection = false;
            }

            bool wasLarge = _documentScanMeta.TryGetValue(doc, out var meta) &&
                            (meta.TotalDocumentChars >= EcoPerformanceGovernor.LargeWordCharacterThreshold || meta.IsEcoActive);

            _documentIssuesCache.Remove(doc);
            _lastParagraphTextByStart.Remove(doc);
            _storyContainersByDoc.Remove(doc);
            _documentQualityCache.Remove(doc);
            _documentScanMeta.Remove(doc);
            _selectionScopeByDoc.Remove(doc);

            if (wasLarge || _documentIssuesCache.Count == 0)
            {
                _engine.TrimMemoryCaches();
            }
        }

        private void CancelActiveJobs()
        {
            _snapshotChunkTimer.Stop();
            _activeSnapshotJob = null;
            _underlineChunkTimer.Stop();
            _activeUnderlineJob = null;
            Interlocked.Exchange(ref _activeBackgroundNlpGeneration, 0);
        }

        private bool IsFullScanScheduledOrActiveFor(Word.Document doc)
        {
            if (_deferredFullScanTimer.Enabled || _pasteDebounceTimer.Enabled)
                return true;
            if (_activeSnapshotJob != null && ReferenceEquals(_activeSnapshotJob.Document, doc))
                return true;
            if (_activeUnderlineJob != null && ReferenceEquals(_activeUnderlineJob.Document, doc))
                return true;
            return Volatile.Read(ref _activeBackgroundNlpGeneration) != 0;
        }

        public void ScheduleDeferredFullDocumentScan(int delayMs = 480)
        {
            _deferredFullScanTimer.Stop();
            _pasteDebounceTimer.Stop();
            _debounceTimer.Stop();
            Interlocked.Increment(ref _scanGeneration);
            CancelActiveJobs();
            ResetDirtySpan();
            _hasPendingTypingChanges = false;
            _hasPendingMultiParagraphPaste = false;

            try
            {
                Word.Document? doc = _app.ActiveDocument;
                if (doc != null)
                {
                    _watchedDoc = doc;
                    _watchedDocLength = doc.Content.End;
                    _lastScannedDocLength = _watchedDocLength;
                }
            }
            catch { }

            _deferredFullScanTimer.Interval = Math.Max(120, delayMs);
            _deferredFullScanTimer.Start();
        }

        private void OnDeferredFullScanTimerTick(object? sender, EventArgs e)
        {
            _deferredFullScanTimer.Stop();
            ScanFullDocumentAsync(allowSmartPartialAutoScan: true);
        }

        private void RecordDirtySpan(int startOffset, int endOffset)
        {
            int lo = Math.Max(0, Math.Min(startOffset, endOffset));
            int hi = Math.Max(lo, Math.Max(startOffset, endOffset));
            if (_pendingDirtyMinOffset < 0 || lo < _pendingDirtyMinOffset)
                _pendingDirtyMinOffset = lo;
            if (_pendingDirtyMaxOffset < 0 || hi > _pendingDirtyMaxOffset)
                _pendingDirtyMaxOffset = hi;
        }

        private void ResetDirtySpan()
        {
            _pendingDirtyMinOffset = -1;
            _pendingDirtyMaxOffset = -1;
        }

        private void TryInitializeWatchedDocumentBaseline()
        {
            try
            {
                Word.Document? doc = _app.ActiveDocument;
                if (doc == null)
                    return;

                _watchedDoc = doc;
                _watchedDocLength = doc.Content.End;
                _lastScannedDocLength = _watchedDocLength;

                Word.Selection? sel = _app.Selection;
                if (sel?.Range != null)
                {
                    _lastObservedSelectionStart = sel.Range.Start;
                    _lastObservedSelectionEnd = sel.Range.End;
                    _hadMultiCharSelection = (_lastObservedSelectionEnd - _lastObservedSelectionStart) >= 2;
                    Word.Range probe = sel.Range.Duplicate;
                    probe.SetRange(_lastObservedSelectionStart, _lastObservedSelectionStart);
                    if (probe.Paragraphs.Count > 0)
                    {
                        Word.Paragraph p1 = probe.Paragraphs[1];
                        _watchedActiveParaStart = p1.Range.Start;
                        _watchedActiveParaText = BuildActiveParagraphFingerprint(p1);
                    }
                }
            }
            catch { }
        }

        private static string BuildActiveParagraphFingerprint(Word.Paragraph activePara)
        {
            string cur = activePara.Range.Text ?? string.Empty;
            if (string.IsNullOrWhiteSpace(cur))
            {
                try
                {
                    Word.Paragraph? prev = activePara.Previous();
                    if (prev != null)
                    {
                        return (prev.Range.Text ?? string.Empty) + "\n" + cur;
                    }
                }
                catch { }
            }
            return cur;
        }

        /// <summary>
        /// O(1) selection-activity hook invoked from <c>WindowSelectionChange</c>.
        /// Detects clipboard pastes (<c>Ctrl+V</c>, Right-Click Paste, Ribbon Paste, and <c>Ctrl+A</c> overwrite pastes)
        /// immediately and tracks the exact dirty character span so pasting into a 300-page book scans only the pasted region.
        /// </summary>
        public void NotifySelectionActivity(Word.Selection? sel)
        {
            if (!IsLiveAutoScanEnabled || sel == null)
                return;

            try
            {
                Word.Document? doc = _app.ActiveDocument;
                if (doc == null)
                    return;

                int selStart = sel.Start;
                int selEnd = sel.End;
                bool isMultiCharSel = (selEnd - selStart) >= 2;
                int docLen = doc.Content.End;

                if (!ReferenceEquals(doc, _watchedDoc))
                {
                    _watchedDoc = doc;
                    _watchedDocLength = docLen;
                    _lastScannedDocLength = docLen;
                    _watchedActiveParaStart = -1;
                    _lastObservedSelectionStart = selStart;
                    _lastObservedSelectionEnd = selEnd;
                    ResetDirtySpan();
                    _watchedActiveParaText = string.Empty;
                    _hadMultiCharSelection = isMultiCharSel;
                    if (docLen > 1 && !_documentIssuesCache.ContainsKey(doc) && !IsFullScanScheduledOrActiveFor(doc))
                    {
                        ScheduleDeferredFullDocumentScan(480);
                    }
                    return;
                }

                int prevSelStart = _lastObservedSelectionStart;
                int prevSelEnd = _lastObservedSelectionEnd;
                _lastObservedSelectionStart = selStart;
                _lastObservedSelectionEnd = selEnd;

                int lenDelta = Math.Abs(docLen - _watchedDocLength);
                bool replacedSelection = _hadMultiCharSelection && !isMultiCharSel;
                _hadMultiCharSelection = isMultiCharSel;

                // Paste / bulk-edit signature: document length jumped by >= 4 chars in a single event,
                // OR user had a multi-char selection (e.g. Ctrl+A) that just collapsed via paste/replace.
                if (lenDelta >= 4 || replacedSelection)
                {
                    if (replacedSelection && lenDelta == 0)
                    {
                        string curFingerprint = _watchedActiveParaText;
                        try
                        {
                            Word.Range? sRange = sel.Range;
                            if (sRange != null)
                            {
                                Word.Range probe = sRange.Duplicate;
                                probe.SetRange(selStart, selStart);
                                if (probe.Paragraphs.Count > 0)
                                {
                                    curFingerprint = BuildActiveParagraphFingerprint(probe.Paragraphs[1]);
                                }
                            }
                        }
                        catch { }

                        if (string.Equals(curFingerprint, _watchedActiveParaText, StringComparison.Ordinal))
                            return;

                        _watchedActiveParaText = curFingerprint;
                    }

                    if ((_activeSnapshotJob != null && ReferenceEquals(_activeSnapshotJob.Document, doc)) ||
                        (_activeUnderlineJob != null && ReferenceEquals(_activeUnderlineJob.Document, doc)))
                    {
                        Interlocked.Increment(ref _scanGeneration);
                        CancelActiveJobs();
                    }

                    int pad = Math.Max(320, lenDelta + 160);
                    Word.WdStoryType selStory = Word.WdStoryType.wdMainTextStory;
                    try { selStory = sel.StoryType; } catch { }
                    if (selStory == Word.WdStoryType.wdMainTextStory)
                    {
                        int dirtyLo = Math.Max(0, Math.Min(prevSelStart, selStart) - pad);
                        int dirtyHi = Math.Min(docLen, Math.Max(prevSelEnd, selEnd) + pad);
                        RecordDirtySpan(dirtyLo, dirtyHi);
                    }
                    else
                    {
                        ResetDirtySpan();
                        _watchedDocLength = docLen;
                        _lastScannedDocLength = docLen;
                        _hasPendingTypingChanges = false;
                        _hasPendingMultiParagraphPaste = false;
                        UserTypingDetected?.Invoke();
                        ScheduleActiveParagraphScan();
                        return;
                    }

                    _watchedDocLength = docLen;
                    _lastScannedDocLength = docLen;
                    _hasPendingTypingChanges = false;
                    _hasPendingMultiParagraphPaste = false;
                    UserTypingDetected?.Invoke();

                    _debounceTimer.Stop();
                    _pasteDebounceTimer.Stop();
                    _pasteDebounceTimer.Start();
                }
            }
            catch
            {
                // Ignore transient COM busy states
            }
        }

        private void OnPasteDebounceTimerTick(object? sender, EventArgs e)
        {
            _pasteDebounceTimer.Stop();
            if (!IsLiveAutoScanEnabled)
                return;

            Word.Document? doc = null;
            int docLen = 0;
            try
            {
                doc = _app.ActiveDocument;
                if (doc != null)
                {
                    docLen = doc.Content.End;
                    _watchedDoc = doc;
                    _watchedDocLength = docLen;
                    _lastScannedDocLength = docLen;
                    _hasPendingTypingChanges = false;
                    _hasPendingMultiParagraphPaste = false;
                }
            }
            catch { }

            if (doc == null)
                return;

            int dirtyMin = _pendingDirtyMinOffset;
            int dirtyMax = _pendingDirtyMaxOffset;
            ResetDirtySpan();

            // On large documents that have already been scanned once, scan ONLY the edited/pasted range instead of all 300 pages!
            if (_documentIssuesCache.ContainsKey(doc) &&
                docLen >= LargeDocTargetedPasteThresholdChars &&
                dirtyMin >= 0 &&
                dirtyMax > dirtyMin &&
                (dirtyMax - dirtyMin) <= (int)(docLen * 0.55))
            {
                if (TryScanDirtyRangeAsync(doc, dirtyMin, Math.Min(docLen, dirtyMax)))
                    return;
            }

            ScanFullDocumentAsync(allowSmartPartialAutoScan: true);
        }

        public void ScheduleActiveParagraphScan()
        {
            if (!IsLiveAutoScanEnabled)
                return;

            _debounceTimer.Stop();
            _debounceTimer.Start();
        }

        private void OnDebounceTimerTick(object? sender, EventArgs e)
        {
            _debounceTimer.Stop();
            if (IsLiveAutoScanEnabled)
            {
                ScanActiveParagraphAsync();
            }
        }

        private void OnLiveTypingWatchTick(object? sender, EventArgs e)
        {
            if (!IsLiveAutoScanEnabled || _deferredFullScanTimer.Enabled)
                return;

            try
            {
                Word.Document? doc = _app.ActiveDocument;
                Word.Selection? sel = _app.Selection;
                if (doc == null || sel == null || sel.Range == null)
                    return;

                // Strictly O(1) document length & collapsed caret paragraph lookup (never calls O(Doc) doc.Paragraphs.Count!)
                int docLen = doc.Content.End;
                int caretStart = sel.Range.Start;
                int caretEnd = sel.Range.End;
                int activeParaStart = -1;
                int activeParaEnd = -1;
                string activeParaText = string.Empty;

                try
                {
                    Word.Range probe = sel.Range.Duplicate;
                    probe.SetRange(caretStart, caretStart);
                    if (probe.Paragraphs.Count > 0)
                    {
                        Word.Paragraph p1 = probe.Paragraphs[1];
                        Word.Range pr = p1.Range;
                        activeParaStart = pr.Start;
                        activeParaEnd = pr.End;
                        activeParaText = BuildActiveParagraphFingerprint(p1);
                    }
                }
                catch { }

                if (!ReferenceEquals(doc, _watchedDoc))
                {
                    bool alreadyScheduled = IsFullScanScheduledOrActiveFor(doc);
                    bool needsInitialScan = docLen > 1 && !_documentIssuesCache.ContainsKey(doc) && !alreadyScheduled;
                    _watchedDoc = doc;
                    _watchedDocLength = docLen;
                    _watchedActiveParaStart = activeParaStart;
                    _lastObservedSelectionStart = caretStart;
                    _lastObservedSelectionEnd = caretEnd;
                    ResetDirtySpan();
                    _lastScannedDocLength = needsInitialScan ? -1 : docLen;
                    _watchedActiveParaText = activeParaText;
                    _hasPendingTypingChanges = false;
                    _hasPendingMultiParagraphPaste = false;
                    if (needsInitialScan)
                    {
                        ScheduleDeferredFullDocumentScan(480);
                    }
                    return;
                }

                // Pure cursor movement (same docLen, different paragraph): update watched paragraph baseline without triggering a scan
                if (docLen == _watchedDocLength && activeParaStart != _watchedActiveParaStart)
                {
                    _watchedActiveParaStart = activeParaStart;
                    _watchedActiveParaText = activeParaText;
                    _lastObservedSelectionStart = caretStart;
                    _lastObservedSelectionEnd = caretEnd;
                }

                if (docLen != _watchedDocLength || !string.Equals(activeParaText, _watchedActiveParaText, StringComparison.Ordinal))
                {
                    int lenDelta = Math.Abs(docLen - _watchedDocLength);
                    if (lenDelta >= 10 ||
                        (_lastScannedDocLength >= 0 && Math.Abs(docLen - _lastScannedDocLength) > 48) ||
                        (activeParaStart != _watchedActiveParaStart && lenDelta >= 4))
                    {
                        _hasPendingMultiParagraphPaste = true;
                        int lo = Math.Max(0, Math.Min(_lastObservedSelectionStart, activeParaStart >= 0 ? activeParaStart : caretStart) - Math.Max(320, lenDelta + 160));
                        int hi = Math.Min(docLen, Math.Max(_lastObservedSelectionEnd, activeParaEnd > 0 ? activeParaEnd : caretEnd) + Math.Max(320, lenDelta + 160));
                        RecordDirtySpan(lo, hi);
                    }

                    // If a background chunked full-doc snapshot/underline job was running, cancel it immediately so typing has zero contention
                    if ((_activeSnapshotJob != null && ReferenceEquals(_activeSnapshotJob.Document, doc)) ||
                        (_activeUnderlineJob != null && ReferenceEquals(_activeUnderlineJob.Document, doc)))
                    {
                        Interlocked.Increment(ref _scanGeneration);
                        CancelActiveJobs();
                    }

                    _watchedDocLength = docLen;
                    _watchedActiveParaStart = activeParaStart;
                    _watchedActiveParaText = activeParaText;
                    _lastObservedSelectionStart = caretStart;
                    _lastObservedSelectionEnd = caretEnd;
                    UserTypingDetected?.Invoke();

                    // If this was a multi-word/paragraph paste that didn't fire SelectionChange, underline rapidly via 220ms paste timer!
                    if (lenDelta >= 10)
                    {
                        _hasPendingTypingChanges = false;
                        _hasPendingMultiParagraphPaste = false;
                        _lastScannedDocLength = docLen;
                        _pasteDebounceTimer.Stop();
                        _pasteDebounceTimer.Start();
                        return;
                    }

                    // User is actively typing single keystrokes; wait until keystrokes pause for 1 tick
                    _hasPendingTypingChanges = true;
                    return;
                }

                if (_hasPendingTypingChanges)
                {
                    bool multiParaEdit = _hasPendingMultiParagraphPaste;
                    _hasPendingTypingChanges = false;
                    _hasPendingMultiParagraphPaste = false;
                    _lastScannedDocLength = docLen;
                    if (multiParaEdit)
                    {
                        int dirtyMin = _pendingDirtyMinOffset;
                        int dirtyMax = _pendingDirtyMaxOffset;
                        ResetDirtySpan();

                        if (_documentIssuesCache.ContainsKey(doc) &&
                            docLen >= LargeDocTargetedPasteThresholdChars &&
                            dirtyMin >= 0 &&
                            dirtyMax > dirtyMin &&
                            (dirtyMax - dirtyMin) <= (int)(docLen * 0.55) &&
                            TryScanDirtyRangeAsync(doc, dirtyMin, Math.Min(docLen, dirtyMax)))
                        {
                            return;
                        }

                        ScanFullDocumentAsync();
                    }
                    else
                    {
                        ResetDirtySpan();
                        ScanActiveParagraphAsync();
                    }
                }
            }
            catch
            {
                // Ignore transient COM busy errors during modal dialogs or IME composition
            }
        }

        private static bool IsIncompleteTypingCluster(string? text)
        {
            if (string.IsNullOrEmpty(text))
                return true;

            string t = text!.Trim();
            if (t.Length <= 1)
                return true;

            bool hasBase = false;
            for (int i = 0; i < t.Length; i++)
            {
                char c = t[i];
                if ((c >= '\u1000' && c <= '\u102A') || c == '\u103F' || (c >= '\u104C' && c <= '\u104F'))
                {
                    hasBase = true;
                    break;
                }
            }
            if (!hasBase)
                return true;

            char last = t[t.Length - 1];
            return last == '\u1039' || last == '\u1031' || (last >= '\u103B' && last <= '\u103E');
        }

        /// <summary>
        /// Scans ONLY the paragraphs overlapping <c>[dirtyStart, dirtyEnd]</c> when pasting or deleting inside a large document,
        /// avoiding expensive full-book re-scans. Returns <c>false</c> if the dirty window exceeds <see cref="MaxDirtyRangeParagraphs"/>.
        /// </summary>
        private bool TryScanDirtyRangeAsync(Word.Document doc, int dirtyStart, int dirtyEnd)
        {
            try
            {
                int docEnd = doc.Content.End;
                int clampedStart = Math.Max(0, Math.Min(dirtyStart, docEnd));
                int clampedEnd = Math.Max(clampedStart, Math.Min(dirtyEnd, docEnd));
                if (clampedEnd <= clampedStart)
                    return false;

                Word.Range dirtyScope = doc.Range(clampedStart, clampedEnd);
                Word.Paragraphs paras = dirtyScope.Paragraphs;
                int pCount = paras.Count;
                if (pCount <= 0 || pCount > MaxDirtyRangeParagraphs)
                    return false;

                var pendingSnapshots = new List<ParagraphSnapshot>(pCount);
                int actualWindowStart = int.MaxValue;
                int actualWindowEnd = -1;

                for (int i = 1; i <= pCount; i++)
                {
                    Word.Range paraRange = paras[i].Range;
                    int s = paraRange.Start;
                    int e = paraRange.End;
                    if (s < actualWindowStart) actualWindowStart = s;
                    if (e > actualWindowEnd) actualWindowEnd = e;

                    string rawBeforeClean = paraRange.Text ?? string.Empty;
                    string rawText = CleanWordControlChars(rawBeforeClean);
                    if (string.IsNullOrWhiteSpace(rawText))
                        continue;

                    bool inTable = rawBeforeClean.IndexOf('\a') >= 0;
                    Word.WdStoryType st = Word.WdStoryType.wdMainTextStory;
                    try { st = paraRange.StoryType; } catch { }

                    pendingSnapshots.Add(new ParagraphSnapshot
                    {
                        StoryType = st,
                        StorySlotId = 0,
                        StoryContainerRange = null,
                        StoryName = GetFriendlyStoryName(st, inTable),
                        ParagraphIndex = i,
                        ParagraphRange = paraRange,
                        StartOffset = s,
                        EndOffset = e,
                        RawText = rawText,
                        NeedsNlpCheck = ContainsMyanmarOrZawgyiCandidate(rawText)
                    });
                }

                if (actualWindowEnd <= actualWindowStart)
                    return true;

                int generation = Volatile.Read(ref _scanGeneration);
                Task.Run(() =>
                {
                    try
                    {
                        var analyzed = new List<(ParagraphSnapshot Snap, List<ProofingIssue> Issues)>(pendingSnapshots.Count);
                        for (int i = 0; i < pendingSnapshots.Count; i++)
                        {
                            if (generation != Volatile.Read(ref _scanGeneration))
                                return;

                            var snap = pendingSnapshots[i];
                            List<ProofingIssue> issues = snap.NeedsNlpCheck
                                ? CheckTextCrashSafe(snap.RawText)
                                : new List<ProofingIssue>(0);
                            analyzed.Add((snap, issues));
                        }

                        SafeBeginInvokeOnSta(() =>
                        {
                            if (generation != Volatile.Read(ref _scanGeneration))
                                return;

                            try
                            {
                                if (!_documentIssuesCache.TryGetValue(doc, out var docList))
                                {
                                    docList = new List<DocumentProofingItem>();
                                    _documentIssuesCache[doc] = docList;
                                }
                                if (!_lastParagraphTextByStart.TryGetValue(doc, out var doneMap))
                                {
                                    doneMap = new Dictionary<long, string>();
                                    _lastParagraphTextByStart[doc] = doneMap;
                                }

                                _underlineManager.ExecuteInSharedProofingBatch(doc, () =>
                                {
                                    docList.RemoveAll(existing =>
                                    {
                                        if (existing.IsResolved)
                                            return true;
                                        if (existing.StorySlotId != 0)
                                            return false;
                                        if (existing.CachedEnd < actualWindowStart - 640 || existing.CachedStart > actualWindowEnd + 640)
                                            return false;

                                        try
                                        {
                                            int s = existing.TargetRange != null ? existing.TargetRange.Start : existing.FallbackStartOffset;
                                            if (existing.TargetRange != null)
                                            {
                                                existing.CachedStart = s;
                                                existing.CachedEnd = existing.TargetRange.End;
                                            }
                                            return s >= actualWindowStart && s < actualWindowEnd;
                                        }
                                        catch
                                        {
                                            return true;
                                        }
                                    });

                                    foreach (var (snap, issues) in analyzed)
                                    {
                                        if (snap.ParagraphRange == null)
                                            continue;

                                        var bound = _underlineManager.BindAndUnderlineRangeIssues(
                                            doc,
                                            snap.ParagraphRange,
                                            snap.StoryName,
                                            snap.ParagraphIndex,
                                            issues,
                                            insideSharedBatch: true,
                                            applyVisualUnderline: true,
                                            preloadedCleanText: snap.RawText,
                                            storyType: snap.StoryType,
                                            storySlotId: snap.StorySlotId,
                                            storyContainerRange: snap.StoryContainerRange);

                                        doneMap[MakeSlotOffsetKey(snap.StorySlotId, snap.StartOffset)] = snap.RawText;
                                        if (bound.Count > 0)
                                            docList.AddRange(bound);
                                    }
                                });

                                docList.Sort((a, b) =>
                                {
                                    int sc = a.StorySlotId.CompareTo(b.StorySlotId);
                                    return sc != 0 ? sc : a.CachedStart.CompareTo(b.CachedStart);
                                });
                                _documentQualityCache.Remove(doc);
                                ScanCompleted?.Invoke(doc, docList.Where(i => !i.IsResolved).ToList());
                            }
                            catch { }
                        });
                    }
                    catch { }
                });

                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Scans the currently edited paragraph (and immediate preceding paragraph across &lt;Enter&gt; newline transitions)
        /// across Main Body, Table cells, or Headers/Footers, merging updated live Word.Range issues into the document cache.
        /// </summary>
        public void ScanActiveParagraphAsync()
        {
            try
            {
                // Never interrupt or overwrite scanning state while a full-document snapshot/underline job is actively running
                if (_activeSnapshotJob != null || _activeUnderlineJob != null)
                    return;

                Word.Document? doc = _app.ActiveDocument;
                Word.Selection? sel = _app.Selection;
                if (doc == null || sel == null || sel.Range == null)
                    return;

                int caretStart = sel.Range.Start;
                bool isCollapsedCaret = caretStart == sel.Range.End;
                Word.Range caretProbe = sel.Range.Duplicate;
                caretProbe.SetRange(caretStart, caretStart);
                Word.Paragraphs paras = caretProbe.Paragraphs;
                if (paras.Count == 0)
                    return;

                Word.Paragraph activePara = paras[1];
                var candidateParas = new List<Word.Paragraph>(2);
                try
                {
                    Word.Paragraph? prev = activePara.Previous();
                    if (prev != null)
                    {
                        candidateParas.Add(prev);
                    }
                }
                catch { }
                candidateParas.Add(activePara);

                var pendingSnapshots = new List<ParagraphSnapshot>(2);
                if (!_lastParagraphTextByStart.TryGetValue(doc, out var updateMap))
                {
                    updateMap = new Dictionary<long, string>();
                    _lastParagraphTextByStart[doc] = updateMap;
                }

                foreach (var para in candidateParas)
                {
                    Word.Range paraRange = para.Range;
                    int startOffset = paraRange.Start;
                    int endOffset = paraRange.End;
                    string rawBeforeClean = paraRange.Text ?? string.Empty;
                    string rawText = CleanWordControlChars(rawBeforeClean);

                    if (string.IsNullOrWhiteSpace(rawText))
                        continue;

                    // O(1) pure C# table cell detection (\a cell marker) — avoids layout-forcing wdWithInTable COM call!
                    bool inTable = rawBeforeClean.IndexOf('\a') >= 0;
                    Word.WdStoryType st = Word.WdStoryType.wdMainTextStory;
                    try { st = paraRange.StoryType; } catch { }
                    (int slotId, Word.Range? containerRange, bool isShapeContainer) = ResolveLiveParagraphStorySlot(doc, paraRange, st);
                    long slotKey = MakeSlotOffsetKey(slotId, startOffset);

                    if (updateMap.TryGetValue(slotKey, out string? prevText) &&
                        string.Equals(prevText, rawText, StringComparison.Ordinal))
                    {
                        bool expectsUnderlines = ContainsMyanmarOrZawgyiCandidate(rawText) && _engine.CheckText(rawText).Count > 0;
                        if (!expectsUnderlines || _underlineManager.HasLiveWavyUnderlineInSpan(doc, startOffset, endOffset, slotId))
                        {
                            continue;
                        }
                    }

                    pendingSnapshots.Add(new ParagraphSnapshot
                    {
                        StoryType = st,
                        StorySlotId = slotId,
                        StoryContainerRange = containerRange,
                        StoryName = GetFriendlyStoryName(st, inTable, isShapeContainer),
                        ParagraphIndex = 1,
                        ParagraphRange = paraRange,
                        StartOffset = startOffset,
                        EndOffset = endOffset,
                        RawText = rawText,
                        NeedsNlpCheck = ContainsMyanmarOrZawgyiCandidate(rawText)
                    });
                }

                if (pendingSnapshots.Count == 0)
                    return;

                int generation = Volatile.Read(ref _scanGeneration);

                Task.Run(() =>
                {
                    var analyzed = new List<(ParagraphSnapshot Snap, List<ProofingIssue> Issues, bool DeferredIncomplete)>(pendingSnapshots.Count);
                    foreach (var snap in pendingSnapshots)
                    {
                        if (generation != Volatile.Read(ref _scanGeneration))
                            return;

                        List<ProofingIssue> issues = snap.NeedsNlpCheck
                            ? CheckTextCrashSafe(snap.RawText)
                            : new List<ProofingIssue>();

                        bool deferredIncomplete = false;
                        if (isCollapsedCaret && issues.Count > 0 && caretStart >= snap.StartOffset && caretStart <= snap.EndOffset)
                        {
                            int caretRel = Math.Max(0, Math.Min(snap.RawText.Length, caretStart - snap.StartOffset));
                            int removed = issues.RemoveAll(iss =>
                                caretRel >= iss.StartIndex &&
                                caretRel <= iss.StartIndex + iss.Length &&
                                IsIncompleteTypingCluster(iss.OriginalText));
                            if (removed > 0)
                            {
                                deferredIncomplete = true;
                            }
                        }

                        analyzed.Add((snap, issues, deferredIncomplete));
                    }

                    SafeBeginInvokeOnSta(() =>
                    {
                        if (generation != Volatile.Read(ref _scanGeneration))
                            return;

                        try
                        {
                            if (!_documentIssuesCache.TryGetValue(doc, out var docList))
                            {
                                docList = new List<DocumentProofingItem>();
                                _documentIssuesCache[doc] = docList;
                            }
                            if (!_lastParagraphTextByStart.TryGetValue(doc, out var doneMap))
                            {
                                doneMap = new Dictionary<long, string>();
                                _lastParagraphTextByStart[doc] = doneMap;
                            }

                            const int DriftWindow = 640;
                            bool needsComWrite = false;
                            foreach (var (snap, issues, _) in analyzed)
                            {
                                if (issues.Count > 0)
                                {
                                    needsComWrite = true;
                                    break;
                                }

                                MyanmarProofingSpanExtractor.ClassifyMyanmarAndLatinPresence(snap.RawText, out bool snapHasMm, out _);
                                if (snapHasMm && !_underlineManager.HasNoProofSpanApplied(doc, snap.StorySlotId, snap.StartOffset, snap.EndOffset))
                                {
                                    needsComWrite = true;
                                    break;
                                }

                                bool hasCachedNear = docList.Any(existing =>
                                    !existing.IsResolved &&
                                    existing.StorySlotId == snap.StorySlotId &&
                                    existing.CachedEnd >= snap.StartOffset - DriftWindow &&
                                    existing.CachedStart <= snap.EndOffset + DriftWindow);
                                if (hasCachedNear || _underlineManager.HasLiveWavyUnderlineInSpan(doc, snap.StartOffset, snap.EndOffset, snap.StorySlotId))
                                {
                                    needsComWrite = true;
                                    break;
                                }

                                if (snap.ParagraphRange != null)
                                {
                                    try
                                    {
                                        Word.WdUnderline pu = snap.ParagraphRange.Font.Underline;
                                        if (SafeUnderlineManager.IsAnyWavyUnderlineStyle(pu) || (int)pu == 9999999)
                                        {
                                            needsComWrite = true;
                                            break;
                                        }
                                    }
                                    catch { }
                                }
                            }

                            // Zero-COM-Write Fast Path: when typing clean text with no underlines to add or clear,
                            // never toggle Word.ScreenUpdating, never open an UndoRecord, and never rebuild WinForms cards!
                            if (!needsComWrite)
                            {
                                foreach (var (snap, _, deferredIncomplete) in analyzed)
                                {
                                    long slotKey = MakeSlotOffsetKey(snap.StorySlotId, snap.StartOffset);
                                    if (!deferredIncomplete)
                                        doneMap[slotKey] = snap.RawText;
                                    else
                                        doneMap.Remove(slotKey);
                                }
                                _documentQualityCache.Remove(doc);
                                return;
                            }

                            _underlineManager.ExecuteInSharedProofingBatch(doc, () =>
                            {
                                foreach (var (snap, issues, deferredIncomplete) in analyzed)
                                {
                                    if (snap.ParagraphRange == null)
                                        continue;

                                    List<DocumentProofingItem> bound = _underlineManager.BindAndUnderlineRangeIssues(
                                        doc,
                                        snap.ParagraphRange,
                                        snap.StoryName,
                                        snap.ParagraphIndex,
                                        issues,
                                        insideSharedBatch: true,
                                        applyVisualUnderline: true,
                                        preloadedCleanText: snap.RawText,
                                        storyType: snap.StoryType,
                                        storySlotId: snap.StorySlotId,
                                        storyContainerRange: snap.StoryContainerRange);

                                    long slotKey = MakeSlotOffsetKey(snap.StorySlotId, snap.StartOffset);
                                    if (!deferredIncomplete)
                                        doneMap[slotKey] = snap.RawText;
                                    else
                                        doneMap.Remove(slotKey);

                                    docList.RemoveAll(existing =>
                                    {
                                        if (existing.IsResolved)
                                            return true;
                                        if (existing.StorySlotId != snap.StorySlotId)
                                            return false;
                                        if (existing.CachedEnd < snap.StartOffset - DriftWindow ||
                                            existing.CachedStart > snap.EndOffset + DriftWindow)
                                        {
                                            return false;
                                        }
                                        try
                                        {
                                            int s = existing.TargetRange != null ? existing.TargetRange.Start : existing.FallbackStartOffset;
                                            if (existing.TargetRange != null)
                                            {
                                                existing.CachedStart = s;
                                                existing.CachedEnd = existing.TargetRange.End;
                                            }
                                            return s >= snap.StartOffset && s < snap.EndOffset;
                                        }
                                        catch
                                        {
                                            return true;
                                        }
                                    });

                                    docList.AddRange(bound);
                                }
                            });

                            _documentQualityCache.Remove(doc);
                            ScanCompleted?.Invoke(doc, docList.Where(i => !i.IsResolved).ToList());
                        }
                        catch
                        {
                            // Ignore
                        }
                    });
                });
            }
            catch
            {
                // Ignore transient COM errors
            }
        }

        /// <summary>
        /// Scans ONLY the user's currently highlighted Word selection (or the active paragraph at the cursor when collapsed),
        /// supporting multi-cell tables, body paragraphs, and headers/footers in milliseconds without scanning the whole document.
        /// Scopes <see cref="GetCachedIssues"/> to the scanned selection until the next Full Document Scan.
        /// </summary>
        public void ScanSelectionAsync()
        {
            try
            {
                _deferredFullScanTimer.Stop();
                _pasteDebounceTimer.Stop();
                _debounceTimer.Stop();

                Word.Document? doc = _app.ActiveDocument;
                Word.Selection? sel = _app.Selection;
                if (doc == null || sel == null || sel.Range == null)
                    return;

                Word.Range selRange = sel.Range.Duplicate;
                Word.Paragraphs paras = selRange.Paragraphs;
                int paraCount = paras.Count;
                if (paraCount <= 0)
                {
                    ScanCompleted?.Invoke(doc, Array.Empty<DocumentProofingItem>());
                    return;
                }

                ScanStarted?.Invoke(doc);

                const int MaxSelectionParagraphs = 1200;
                int limit = Math.Min(paraCount, MaxSelectionParagraphs);
                var pendingSnapshots = new List<ParagraphSnapshot>(Math.Min(limit, 128));
                int minStart = int.MaxValue;
                int maxEnd = int.MinValue;
                int primarySlotId = 0;

                for (int pIdx = 1; pIdx <= limit; pIdx++)
                {
                    try
                    {
                        Word.Paragraph para = paras[pIdx];
                        Word.Range paraRange = para.Range;
                        int startOffset = paraRange.Start;
                        int endOffset = paraRange.End;
                        if (startOffset < minStart) minStart = startOffset;
                        if (endOffset > maxEnd) maxEnd = endOffset;

                        string rawBeforeClean = paraRange.Text ?? string.Empty;
                        string rawText = CleanWordControlChars(rawBeforeClean);
                        if (string.IsNullOrWhiteSpace(rawText))
                            continue;

                        bool inTable = rawBeforeClean.IndexOf('\a') >= 0;
                        Word.WdStoryType st = Word.WdStoryType.wdMainTextStory;
                        try { st = paraRange.StoryType; } catch { }
                        (int slotId, Word.Range? containerRange, bool isShapeContainer) = ResolveLiveParagraphStorySlot(doc, paraRange, st);
                        primarySlotId = slotId;

                        pendingSnapshots.Add(new ParagraphSnapshot
                        {
                            StoryType = st,
                            StorySlotId = slotId,
                            StoryContainerRange = containerRange,
                            StoryName = GetFriendlyStoryName(st, inTable, isShapeContainer),
                            ParagraphIndex = pIdx,
                            ParagraphRange = paraRange,
                            StartOffset = startOffset,
                            EndOffset = endOffset,
                            RawText = rawText,
                            NeedsNlpCheck = ContainsMyanmarOrZawgyiCandidate(rawText)
                        });
                    }
                    catch
                    {
                        // Skip inaccessible cell/paragraph
                    }
                }

                if (minStart <= maxEnd)
                {
                    _selectionScopeByDoc[doc] = (primarySlotId, minStart, maxEnd);
                }

                if (pendingSnapshots.Count == 0)
                {
                    ScanCompleted?.Invoke(doc, GetCachedIssues(doc));
                    return;
                }

                int generation = Interlocked.Increment(ref _scanGeneration);
                Task.Run(() =>
                {
                    int selectionHiddenZwsp = 0;
                    var analyzed = new List<(ParagraphSnapshot Snap, List<ProofingIssue> Issues)>(pendingSnapshots.Count);
                    for (int idx = 0; idx < pendingSnapshots.Count; idx++)
                    {
                        if (generation != Volatile.Read(ref _scanGeneration))
                            return;

                        var snap = pendingSnapshots[idx];
                        selectionHiddenZwsp += MyanmarZwspToolkit.CountZeroWidthChars(snap.RawText);
                        List<ProofingIssue> issues = snap.NeedsNlpCheck
                            ? CheckTextCrashSafe(snap.RawText)
                            : new List<ProofingIssue>();
                        analyzed.Add((snap, issues));
                    }

                    SafeBeginInvokeOnSta(() =>
                    {
                        if (generation != Volatile.Read(ref _scanGeneration))
                            return;

                        try
                        {
                            if (!_documentIssuesCache.TryGetValue(doc, out var docList))
                            {
                                docList = new List<DocumentProofingItem>();
                                _documentIssuesCache[doc] = docList;
                            }
                            if (!_lastParagraphTextByStart.TryGetValue(doc, out var doneMap))
                            {
                                doneMap = new Dictionary<long, string>();
                                _lastParagraphTextByStart[doc] = doneMap;
                            }

                            const int DriftWindow = 640;
                            _underlineManager.ExecuteInSharedProofingBatch(doc, () =>
                            {
                                foreach (var (snap, issues) in analyzed)
                                {
                                    if (snap.ParagraphRange == null)
                                        continue;

                                    List<DocumentProofingItem> bound = _underlineManager.BindAndUnderlineRangeIssues(
                                        doc,
                                        snap.ParagraphRange,
                                        snap.StoryName,
                                        snap.ParagraphIndex,
                                        issues,
                                        insideSharedBatch: true,
                                        applyVisualUnderline: true,
                                        preloadedCleanText: snap.RawText,
                                        storyType: snap.StoryType,
                                        storySlotId: snap.StorySlotId,
                                        storyContainerRange: snap.StoryContainerRange);

                                    long slotKey = MakeSlotOffsetKey(snap.StorySlotId, snap.StartOffset);
                                    doneMap[slotKey] = snap.RawText;

                                    docList.RemoveAll(existing =>
                                    {
                                        if (existing.IsResolved)
                                            return true;
                                        if (existing.StorySlotId != snap.StorySlotId)
                                            return false;
                                        if (existing.CachedEnd < snap.StartOffset - DriftWindow ||
                                            existing.CachedStart > snap.EndOffset + DriftWindow)
                                        {
                                            return false;
                                        }
                                        try
                                        {
                                            int s = existing.TargetRange != null ? existing.TargetRange.Start : existing.FallbackStartOffset;
                                            if (existing.TargetRange != null)
                                            {
                                                existing.CachedStart = s;
                                                existing.CachedEnd = existing.TargetRange.End;
                                            }
                                            return s >= snap.StartOffset && s < snap.EndOffset;
                                        }
                                        catch
                                        {
                                            return true;
                                        }
                                    });

                                    docList.AddRange(bound);
                                }
                            });

                            _documentScanMeta[doc] = new WordScanOutcomeMetadata
                            {
                                IsEcoActive = _lastEcoActive,
                                ScannedParagraphCount = pendingSnapshots.Count,
                                HiddenZeroWidthCount = selectionHiddenZwsp
                            };
                            _documentQualityCache.Remove(doc);
                            ScanCompleted?.Invoke(doc, GetCachedIssues(doc));
                        }
                        catch
                        {
                            ScanCompleted?.Invoke(doc, GetCachedIssues(doc));
                        }
                    });
                });
            }
            catch
            {
                // Ignore transient COM errors
            }
        }

        /// <summary>
        /// Scans Main Body, Tables, and Headers/Footers (StoryRanges) across the entire active document
        /// using non-blocking whole-story / time-sliced STA extraction, hardware-throttled background NLP,
        /// and wall-clock-budgeted chunked underlining so Word never freezes on 50–500+ page documents.
        /// When <paramref name="allowSmartPartialAutoScan"/> is true (e.g. automatic DocumentOpen trigger),
        /// huge documents only quick-scan the active/visible paragraph window so weak ("potato") PCs stay at ~0% idle load.
        /// </summary>
        public void ScanFullDocumentAsync(bool allowSmartPartialAutoScan = false)
        {
            try
            {
                _deferredFullScanTimer.Stop();
                _pasteDebounceTimer.Stop();
                _debounceTimer.Stop();
                Word.Document? doc = _app.ActiveDocument;
                if (doc == null)
                    return;

                _selectionScopeByDoc.Remove(doc);

                int generation = Interlocked.Increment(ref _scanGeneration);
                CancelActiveJobs();
                Interlocked.Exchange(ref _activeBackgroundNlpGeneration, generation);
                ResetDirtySpan();

                int docCharLen = 0;
                try { docCharLen = doc.Content.End; } catch { }
                int caretOffset = 0;
                try { caretOffset = _app.Selection?.Start ?? 0; } catch { }

                _watchedDoc = doc;
                _watchedDocLength = docCharLen;
                _lastScannedDocLength = docCharLen;

                bool isLargeDoc = EcoPerformanceGovernor.IsLargeWordDocument(0, docCharLen);
                EcoRuntimeBudgets openBudgets = EcoPerformanceGovernor.ComputeBudgets(isLargeDoc);
                UpdateEcoActiveState(openBudgets.IsEcoActive);

                ScanStarted?.Invoke(doc);
                ScanProgressChanged?.Invoke(5, UiLocalizer.Pick("Reading document text...", "စာသားဖတ်ယူနေသည်..."));

                // Instant <0.3s visible-page preview on large documents when user clicks [Scan Doc] so nearby issues appear right away
                if (!allowSmartPartialAutoScan && docCharLen >= 20_000)
                {
                    TryEmitInstantVisiblePagePreview(doc, generation, Math.Max(0, caretOffset), docCharLen, openBudgets);
                }

                // Always yield one WinForms message-pump turn via _snapshotChunkTimer so Task Pane progress UI & [Stop] button
                // complete layout and WM_PAINT before any COM StoryRanges / Paragraphs calls execute on STA!
                var snapshotJob = new PendingSnapshotCollectionJob
                {
                    Generation = generation,
                    Document = doc,
                    CaretFocusOffset = Math.Max(0, caretOffset),
                    TotalDocumentChars = docCharLen,
                    AllowSmartPartialAutoScan = allowSmartPartialAutoScan,
                    CheckedSmartPartial = false,
                    StoryTypeIndex = 0
                };

                _activeSnapshotJob = snapshotJob;
                _snapshotChunkTimer.Interval = allowSmartPartialAutoScan ? 24 : 15;
                _snapshotChunkTimer.Start();
            }
            catch
            {
                // Ignore
            }
        }

        private void TryEmitInstantVisiblePagePreview(
            Word.Document doc,
            int generation,
            int caretOffset,
            int docCharLen,
            EcoRuntimeBudgets budgets)
        {
            try
            {
                int winStart = Math.Max(0, caretOffset - 2_500);
                int winEnd = Math.Min(docCharLen, winStart + 7_500);
                if (winEnd <= winStart)
                    return;

                Word.Range winRange = doc.Range(winStart, winEnd);
                string winProbe = winRange.Text ?? string.Empty;
                if (string.IsNullOrWhiteSpace(winProbe) || !ContainsMyanmarOrZawgyiCandidate(winProbe))
                    return;

                Word.Paragraphs paras = winRange.Paragraphs;
                var previewSnaps = new List<ParagraphSnapshot>(32);
                int pIdx = 0;
                foreach (Word.Paragraph p in paras)
                {
                    pIdx++;
                    if (pIdx > 45)
                        break;
                    Word.Range? pr = null;
                    try { pr = p.Range; } catch { continue; }
                    if (pr == null) continue;
                    string raw = pr.Text ?? string.Empty;
                    if (!ContainsMyanmarOrZawgyiCandidate(raw))
                        continue;
                    string clean = CleanWordControlChars(raw);
                    if (string.IsNullOrWhiteSpace(clean))
                        continue;
                    bool inTbl = raw.IndexOf('\a') >= 0;
                    previewSnaps.Add(new ParagraphSnapshot
                    {
                        StoryType = Word.WdStoryType.wdMainTextStory,
                        StorySlotId = 0,
                        StoryContainerRange = null,
                        StoryName = GetFriendlyStoryName(Word.WdStoryType.wdMainTextStory, inTbl),
                        ParagraphIndex = pIdx,
                        ParagraphRange = pr,
                        StartOffset = pr.Start,
                        EndOffset = pr.End,
                        RawText = clean,
                        NeedsNlpCheck = true
                    });
                }

                if (previewSnaps.Count == 0)
                    return;

                Task.Run(() =>
                {
                    if (generation != Volatile.Read(ref _scanGeneration))
                        return;

                    var analyzedPreview = new List<(ParagraphSnapshot Snap, List<ProofingIssue> Issues)>(previewSnaps.Count);
                    int issueSum = 0;
                    for (int i = 0; i < previewSnaps.Count; i++)
                    {
                        if (generation != Volatile.Read(ref _scanGeneration))
                            return;
                        var found = CheckTextCrashSafe(previewSnaps[i].RawText);
                        if (found.Count > 0)
                        {
                            analyzedPreview.Add((previewSnaps[i], found));
                            issueSum += found.Count;
                        }
                    }

                    if (issueSum == 0 || generation != Volatile.Read(ref _scanGeneration))
                        return;

                    SafeBeginInvokeOnSta(() =>
                    {
                        if (generation != Volatile.Read(ref _scanGeneration))
                            return;
                        // Only emit preview if the full scan hasn't already completed
                        if (_activeSnapshotJob == null && _activeUnderlineJob == null &&
                            Volatile.Read(ref _activeBackgroundNlpGeneration) != generation)
                        {
                            return;
                        }

                        try
                        {
                            var previewItems = new List<DocumentProofingItem>(issueSum);
                            int previewUnderlineBudget = Math.Min(24, budgets.WordVisualUnderlineCap);
                            _underlineManager.ExecuteInSharedProofingBatch(doc, () =>
                            {
                                foreach (var (snap, issues) in analyzedPreview)
                                {
                                    if (snap.ParagraphRange == null)
                                        continue;
                                    bool canUl = _underlineManager.GetTrackedCountForDocument(doc) < previewUnderlineBudget;
                                    var bound = _underlineManager.BindAndUnderlineRangeIssues(
                                        doc,
                                        snap.ParagraphRange,
                                        snap.StoryName,
                                        snap.ParagraphIndex,
                                        issues,
                                        insideSharedBatch: true,
                                        applyVisualUnderline: canUl,
                                        preloadedCleanText: snap.RawText,
                                        storyType: snap.StoryType,
                                        maxLiveUnderlines: previewUnderlineBudget,
                                        allowResidualWavyScrub: false,
                                        storySlotId: snap.StorySlotId,
                                        storyContainerRange: snap.StoryContainerRange);
                                    if (bound.Count > 0)
                                        previewItems.AddRange(bound);
                                }
                            });

                            if (previewItems.Count > 0)
                            {
                                _documentIssuesCache[doc] = previewItems;
                                ScanViewportPreviewReady?.Invoke(doc, previewItems);
                            }
                        }
                        catch { }
                    });
                });
            }
            catch { }
        }

        private bool TryStartSmartPartialViewportScan(
            Word.Document doc,
            int generation,
            int caretOffset,
            int docCharLen,
            EcoRuntimeBudgets budgets)
        {
            try
            {
                int halfSpanBefore = 6_000;
                int spanAfter = Math.Max(12_000, budgets.MaxAutoOpenWordChars - halfSpanBefore);
                int winStart = Math.Max(0, caretOffset - halfSpanBefore);
                int winEnd = Math.Min(docCharLen, winStart + budgets.MaxAutoOpenWordChars);
                if (winEnd - winStart < budgets.MaxAutoOpenWordChars && winStart > 0)
                {
                    winStart = Math.Max(0, winEnd - budgets.MaxAutoOpenWordChars);
                }

                Word.Range windowRange = doc.Range(winStart, winEnd);
                Word.Paragraphs paras = windowRange.Paragraphs;
                int pCount = paras.Count;
                if (pCount <= 0)
                    return false;

                try
                {
                    windowRange.Start = paras[1].Range.Start;
                    windowRange.End = paras[pCount].Range.End;
                }
                catch { }

                var partialSnapshots = new List<ParagraphSnapshot>(Math.Min(pCount, budgets.MaxAutoOpenWordParagraphs));
                if (!TryCollectPlainStoryFast(windowRange, Word.WdStoryType.wdMainTextStory, storySlotId: 0, storyContainerRange: null, isShapeOverride: false, partialSnapshots))
                {
                    int limit = Math.Min(pCount, budgets.MaxAutoOpenWordParagraphs);
                    for (int i = 1; i <= limit; i++)
                    {
                        Word.Range? pr = null;
                        try { pr = paras[i].Range; } catch { continue; }
                        if (pr == null) continue;
                        string raw = pr.Text ?? string.Empty;
                        if (string.IsNullOrWhiteSpace(raw)) continue;
                        bool inTbl = raw.IndexOf('\a') >= 0;
                        string clean = CleanWordControlChars(raw);
                        partialSnapshots.Add(new ParagraphSnapshot
                        {
                            StoryType = Word.WdStoryType.wdMainTextStory,
                            StorySlotId = 0,
                            StoryContainerRange = null,
                            StoryName = GetFriendlyStoryName(Word.WdStoryType.wdMainTextStory, inTbl),
                            ParagraphIndex = i,
                            ParagraphRange = pr,
                            StartOffset = pr.Start,
                            EndOffset = pr.End,
                            RawText = clean,
                            NeedsNlpCheck = ContainsMyanmarOrZawgyiCandidate(clean)
                        });
                    }
                }
                else if (partialSnapshots.Count > budgets.MaxAutoOpenWordParagraphs)
                {
                    partialSnapshots.RemoveRange(budgets.MaxAutoOpenWordParagraphs, partialSnapshots.Count - budgets.MaxAutoOpenWordParagraphs);
                }

                LaunchBackgroundNlpAndUnderline(doc, generation, partialSnapshots, new List<(int, Word.WdStoryType, Word.Range)>(0), caretOffset, wasPartialAutoScan: true, docCharLen);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private void OnSnapshotChunkTimerTick(object? sender, EventArgs e)
        {
            var job = _activeSnapshotJob;
            if (job == null || job.Generation != Volatile.Read(ref _scanGeneration))
            {
                _snapshotChunkTimer.Stop();
                _activeSnapshotJob = null;
                return;
            }

            try
            {
                if (!job.CheckedSmartPartial)
                {
                    job.CheckedSmartPartial = true;
                    if (job.AllowSmartPartialAutoScan)
                    {
                        bool isLargeDoc = EcoPerformanceGovernor.IsLargeWordDocument(0, job.TotalDocumentChars);
                        EcoRuntimeBudgets openBudgets = EcoPerformanceGovernor.ComputeBudgets(isLargeDoc);
                        if (isLargeDoc || (openBudgets.IsEcoActive && job.TotalDocumentChars >= 16_000))
                        {
                            if (TryStartSmartPartialViewportScan(job.Document, job.Generation, job.CaretFocusOffset, job.TotalDocumentChars, openBudgets))
                            {
                                _snapshotChunkTimer.Stop();
                                _activeSnapshotJob = null;
                                return;
                            }
                        }
                    }
                }

                int sliceBudgetMs = job.AllowSmartPartialAutoScan ? MaxSnapshotChunkWallMs : 18;
                if (ProcessSnapshotCollectionSlice(job, sliceBudgetMs))
                {
                    _snapshotChunkTimer.Stop();
                    _activeSnapshotJob = null;
                    int docChars = job.TotalDocumentChars;
                    if (docChars <= 0)
                    {
                        try { docChars = job.Document.Content.End; } catch { }
                    }
                    LaunchBackgroundNlpAndUnderline(job.Document, job.Generation, job.Snapshots, job.CollectedContainers, job.CaretFocusOffset, wasPartialAutoScan: false, docChars);
                }
                else
                {
                    int totalChars = Math.Max(1, job.TotalDocumentChars);
                    int readChars = job.StoryTypeIndex == 0
                        ? Math.Min(totalChars, Math.Max(0, job.CurrentBlockCursorOffset))
                        : totalChars;
                    int pct = Math.Min(24, 5 + (int)((long)readChars * 19L / totalChars));
                    int readDispPct = Math.Min(99, (int)((long)readChars * 100L / totalChars));
                    ScanProgressChanged?.Invoke(
                        pct,
                        UiLocalizer.Pick(
                            $"Reading document ({readDispPct}% • {job.Snapshots.Count:N0} blocks)",
                            $"စာသားဖတ်ယူနေသည် ({readDispPct}% • {job.Snapshots.Count:N0} ပိုဒ်)"));
                }
            }
            catch
            {
                _snapshotChunkTimer.Stop();
                _activeSnapshotJob = null;
                Interlocked.CompareExchange(ref _activeBackgroundNlpGeneration, 0, job.Generation);
            }
        }

        private static bool IsDuplicateContainerRange(List<Word.Range> visited, Word.Range candidate)
        {
            for (int i = 0; i < visited.Count; i++)
            {
                try
                {
                    if (candidate.IsEqual(visited[i]))
                        return true;
                }
                catch { }
            }
            return false;
        }

        private static int RegisterStoryContainerSlot(PendingSnapshotCollectionJob job, Word.WdStoryType storyType, Word.Range containerRange)
        {
            if (storyType == Word.WdStoryType.wdMainTextStory && !job.CurrentContainerIsShape)
                return 0;

            job.VisitedContainerRanges.Add(containerRange);
            int slotId;
            if (storyType == Word.WdStoryType.wdFootnotesStory && !job.CurrentContainerIsShape)
            {
                slotId = 1;
            }
            else if (storyType == Word.WdStoryType.wdEndnotesStory && !job.CurrentContainerIsShape)
            {
                slotId = 2;
            }
            else
            {
                slotId = job.NextDynamicSlotId++;
            }

            job.CollectedContainers.Add((slotId, storyType, containerRange));
            return slotId;
        }

        private static void AdvanceNextStoryRangeSafe(PendingSnapshotCollectionJob job, Word.WdStoryType storyType)
        {
            job.BlockWindowModeInitialized = false;
            job.LastCollectedParaEndOffset = -1;
            job.RunningParagraphNumber = 1;

            if (job.CurrentContainerIsShape || job.CurrentStoryRange == null || job.StoryHopCount >= MaxStoryChainHops)
            {
                job.CurrentStoryRange = null;
                return;
            }

            try
            {
                Word.Range? next = job.CurrentStoryRange.NextStoryRange;
                if (next == null)
                {
                    job.CurrentStoryRange = null;
                    return;
                }

                job.StoryHopCount++;
                if (IsDuplicateContainerRange(job.VisitedContainerRanges, next))
                {
                    job.CurrentStoryRange = null;
                    return;
                }

                job.CurrentStoryRange = next;
                job.CurrentStorySlotId = RegisterStoryContainerSlot(job, storyType, next);
            }
            catch
            {
                job.CurrentStoryRange = null;
            }
        }

        private static void CollectShapeTextRangesRecursive(Word.Shape shape, List<Word.Range> visited, List<Word.Range> output, int depth)
        {
            if (shape == null || depth > 5 || output.Count >= MaxShapesPerFullScan)
                return;

            try
            {
                // msoGroup == 6, msoCanvas == 20 in Microsoft.Office.Core.MsoShapeType
                int sType = (int)shape.Type;
                if (sType == 6)
                {
                    Word.GroupShapes groupItems = shape.GroupItems;
                    int gCount = groupItems.Count;
                    for (int g = 1; g <= gCount && output.Count < MaxShapesPerFullScan; g++)
                    {
                        try
                        {
                            CollectShapeTextRangesRecursive(groupItems[g], visited, output, depth + 1);
                        }
                        catch { }
                    }
                    return;
                }
                if (sType == 20)
                {
                    Word.CanvasShapes canvasItems = shape.CanvasItems;
                    int cCount = canvasItems.Count;
                    for (int c = 1; c <= cCount && output.Count < MaxShapesPerFullScan; c++)
                    {
                        try
                        {
                            CollectShapeTextRangesRecursive(canvasItems[c], visited, output, depth + 1);
                        }
                        catch { }
                    }
                    return;
                }
            }
            catch { }

            try
            {
                Word.TextFrame tf = shape.TextFrame;
                if (tf != null && tf.HasText != 0)
                {
                    Word.Range tr = tf.TextRange;
                    if (tr != null && !IsDuplicateContainerRange(visited, tr) && !IsDuplicateContainerRange(output, tr))
                    {
                        output.Add(tr);
                    }
                }
            }
            catch { }
        }

        private static void EnumerateModernDrawingShapesOnce(PendingSnapshotCollectionJob job)
        {
            job.ShapesEnumerated = true;
            // Skip enumerating floating DrawingML shapes during automatic DocumentOpen if Eco Mode is active on a medium-large doc
            if (job.AllowSmartPartialAutoScan && job.TotalDocumentChars >= 12_000)
                return;

            try
            {
                Word.Shapes bodyShapes = job.Document.Shapes;
                int sCount = bodyShapes.Count;
                for (int i = 1; i <= sCount && job.PendingShapeTextRanges.Count < MaxShapesPerFullScan; i++)
                {
                    try
                    {
                        CollectShapeTextRangesRecursive(bodyShapes[i], job.VisitedContainerRanges, job.PendingShapeTextRanges, 0);
                    }
                    catch { }
                }
            }
            catch { }

            // Only probe per-section Header/Footer Shapes when the document actually contains header/footer story containers
            if (job.CollectedContainers.Count == 0)
                return;

            try
            {
                Word.Sections sections = job.Document.Sections;
                int secCount = Math.Min(sections.Count, 16);
                Word.WdHeaderFooterIndex[] hfIndices =
                {
                    Word.WdHeaderFooterIndex.wdHeaderFooterPrimary,
                    Word.WdHeaderFooterIndex.wdHeaderFooterFirstPage,
                    Word.WdHeaderFooterIndex.wdHeaderFooterEvenPages
                };

                for (int sec = 1; sec <= secCount && job.PendingShapeTextRanges.Count < MaxShapesPerFullScan; sec++)
                {
                    Word.Section section = sections[sec];
                    for (int h = 0; h < hfIndices.Length && job.PendingShapeTextRanges.Count < MaxShapesPerFullScan; h++)
                    {
                        try
                        {
                            Word.HeaderFooter hdr = section.Headers[hfIndices[h]];
                            if (hdr != null && hdr.Exists)
                            {
                                Word.Shapes hShapes = hdr.Shapes;
                                int hc = hShapes.Count;
                                for (int k = 1; k <= hc && job.PendingShapeTextRanges.Count < MaxShapesPerFullScan; k++)
                                {
                                    try { CollectShapeTextRangesRecursive(hShapes[k], job.VisitedContainerRanges, job.PendingShapeTextRanges, 0); } catch { }
                                }
                            }
                        }
                        catch { }

                        if (job.PendingShapeTextRanges.Count >= MaxShapesPerFullScan)
                            break;

                        try
                        {
                            Word.HeaderFooter ftr = section.Footers[hfIndices[h]];
                            if (ftr != null && ftr.Exists)
                            {
                                Word.Shapes fShapes = ftr.Shapes;
                                int fc = fShapes.Count;
                                for (int k = 1; k <= fc && job.PendingShapeTextRanges.Count < MaxShapesPerFullScan; k++)
                                {
                                    try { CollectShapeTextRangesRecursive(fShapes[k], job.VisitedContainerRanges, job.PendingShapeTextRanges, 0); } catch { }
                                }
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }

        /// <summary>
        /// Collects paragraph snapshots within a strict wall-clock millisecond slice (<paramref name="budgetMs"/>)
        /// across Main Body, Tables, Footnotes, Endnotes, All Headers/Footers, Legacy TextFrames, and Modern DrawingML Shapes &amp; Grouped Shapes.
        /// Strictly 100% READ-ONLY (never mutates <c>NoProofing</c>, <c>Font</c>, or <c>Saved</c> during collection!).
        /// Returns <c>true</c> when all stories and shapes are collected.
        /// </summary>
        private bool ProcessSnapshotCollectionSlice(PendingSnapshotCollectionJob job, int budgetMs)
        {
            var sw = Stopwatch.StartNew();

            while (job.StoryTypeIndex < TargetStoryTypes.Length)
            {
                job.CurrentContainerIsShape = false;
                Word.WdStoryType storyType = TargetStoryTypes[job.StoryTypeIndex];

                if (job.CurrentStoryRange == null)
                {
                    try
                    {
                        job.CurrentStoryRange = job.Document.StoryRanges[storyType];
                    }
                    catch
                    {
                        job.StoryTypeIndex++;
                        continue;
                    }

                    if (job.CurrentStoryRange == null)
                    {
                        job.StoryTypeIndex++;
                        continue;
                    }

                    job.StoryHopCount = 0;
                    job.BlockWindowModeInitialized = false;
                    job.LastCollectedParaEndOffset = -1;
                    job.RunningParagraphNumber = 1;
                    job.CurrentStorySlotId = RegisterStoryContainerSlot(job, storyType, job.CurrentStoryRange);
                }

                if (!DrainCurrentStoryContainerSlice(job, storyType, sw, budgetMs))
                    return false;

                job.StoryTypeIndex++;
            }

            // Phase 2: Modern DrawingML Shapes, Callouts, Banners, and Recursively Grouped Shapes (deduplicated against wdTextFrameStory)
            if (!job.ShapesEnumerated)
            {
                EnumerateModernDrawingShapesOnce(job);
                if (sw.ElapsedMilliseconds >= budgetMs && job.PendingShapeTextRanges.Count > 0)
                    return false;
            }

            while (job.PendingShapeIndex < job.PendingShapeTextRanges.Count)
            {
                job.CurrentContainerIsShape = true;
                if (job.CurrentStoryRange == null)
                {
                    Word.Range shapeRange = job.PendingShapeTextRanges[job.PendingShapeIndex];
                    Word.WdStoryType st = Word.WdStoryType.wdTextFrameStory;
                    try { st = shapeRange.StoryType; } catch { }
                    job.CurrentStoryRange = shapeRange;
                    job.BlockWindowModeInitialized = false;
                    job.LastCollectedParaEndOffset = -1;
                    job.RunningParagraphNumber = 1;
                    job.CurrentStorySlotId = RegisterStoryContainerSlot(job, st, shapeRange);
                }

                Word.WdStoryType activeShapeStory = Word.WdStoryType.wdTextFrameStory;
                try { activeShapeStory = job.CurrentStoryRange.StoryType; } catch { }

                if (!DrainCurrentStoryContainerSlice(job, activeShapeStory, sw, budgetMs))
                    return false;

                job.PendingShapeIndex++;
            }

            return true;
        }

        private bool DrainCurrentStoryContainerSlice(
            PendingSnapshotCollectionJob job,
            Word.WdStoryType storyType,
            Stopwatch sw,
            int budgetMs)
        {
            const int BlockWindowChars = 4096;

            while (job.CurrentStoryRange != null)
            {
                Word.Range? containerRef = job.CurrentStorySlotId == 0 ? null : job.CurrentStoryRange;

                if (!job.BlockWindowModeInitialized)
                {
                    // Tier 1: Ultra-Fast Whole-Story Single-Read Path (zero per-paragraph COM calls!)
                    if (TryCollectPlainStoryFast(job.CurrentStoryRange, storyType, job.CurrentStorySlotId, containerRef, job.CurrentContainerIsShape, job.Snapshots))
                    {
                        AdvanceNextStoryRangeSafe(job, storyType);
                        if (sw.ElapsedMilliseconds >= budgetMs)
                            return false;
                        continue;
                    }

                    // Whole-story non-Myanmar fast skip before Tier 2:
                    // Avoids enumerating header/footer/shape/body Paragraphs when containers hold only English, numbers, or graphics!
                    try
                    {
                        string storyProbe = job.CurrentStoryRange.Text ?? string.Empty;
                        if (string.IsNullOrWhiteSpace(storyProbe) ||
                            (!ContainsMyanmarOrZawgyiCandidate(storyProbe) &&
                             !_underlineManager.HasEverAppliedWavyUnderlines(job.Document)))
                        {
                            AdvanceNextStoryRangeSafe(job, storyType);
                            if (sw.ElapsedMilliseconds >= budgetMs)
                                return false;
                            continue;
                        }
                    }
                    catch { }

                    // Tier 2: O(1) 4KB Windowed Block Scanner — completely eliminates Word's O(N²) Paragraphs[pIndex] slowdown
                    // on 5,000–50,000+ paragraph/table-cell documents!
                    try
                    {
                        job.CurrentStoryStartOffset = job.CurrentStoryRange.Start;
                        job.CurrentStoryEndOffset = job.CurrentStoryRange.End;
                        job.CurrentBlockCursorOffset = job.CurrentStoryStartOffset;
                        job.LastCollectedParaEndOffset = job.CurrentStoryStartOffset;
                        job.RunningParagraphNumber = 1;
                        job.BlockWindowModeInitialized = true;
                    }
                    catch
                    {
                        AdvanceNextStoryRangeSafe(job, storyType);
                        continue;
                    }
                }

                bool docHasPriorUnderlines = _underlineManager.HasEverAppliedWavyUnderlines(job.Document);

                while (job.CurrentBlockCursorOffset < job.CurrentStoryEndOffset)
                {
                    int winStart = job.CurrentBlockCursorOffset;
                    int rawWinEnd = Math.Min(job.CurrentStoryEndOffset, winStart + BlockWindowChars);
                    if (rawWinEnd <= winStart)
                    {
                        job.CurrentBlockCursorOffset = job.CurrentStoryEndOffset;
                        break;
                    }

                    Word.Range? winRange = null;
                    try
                    {
                        if (job.CurrentStorySlotId == 0 && !job.CurrentContainerIsShape)
                        {
                            winRange = job.Document.Range(winStart, rawWinEnd);
                        }
                        else
                        {
                            winRange = job.CurrentStoryRange.Duplicate;
                            winRange.SetRange(winStart, rawWinEnd);
                        }
                    }
                    catch
                    {
                        job.CurrentBlockCursorOffset = rawWinEnd;
                        continue;
                    }

                    string winText = string.Empty;
                    try { winText = winRange.Text ?? string.Empty; } catch { }

                    // Fast Path 2A: Plain 4KB prose window (1:1 CP alignment and no table cell markers inside this window)
                    // Splits paragraphs in pure C# (~0.05ms) even if another page of the document contains tables or logos!
                    if (winText.Length > 0 &&
                        (rawWinEnd - winStart) == winText.Length &&
                        winText.IndexOf('\a') < 0)
                    {
                        int safeLen = rawWinEnd >= job.CurrentStoryEndOffset
                            ? winText.Length
                            : winText.LastIndexOf('\r') + 1;

                        if (safeLen > 0)
                        {
                            string storyLabel = GetFriendlyStoryName(storyType, inTable: false, job.CurrentContainerIsShape);
                            int segStart = 0;
                            for (int i = 0; i < safeLen; i++)
                            {
                                if (winText[i] == '\r')
                                {
                                    int segEnd = i + 1;
                                    AppendFastParagraphSlice(winText, winStart, segStart, segEnd, storyType, job.CurrentStorySlotId, containerRef, storyLabel, job.RunningParagraphNumber, job.Snapshots);
                                    job.RunningParagraphNumber++;
                                    segStart = segEnd;
                                }
                            }
                            if (segStart < safeLen)
                            {
                                AppendFastParagraphSlice(winText, winStart, segStart, safeLen, storyType, job.CurrentStorySlotId, containerRef, storyLabel, job.RunningParagraphNumber, job.Snapshots);
                                job.RunningParagraphNumber++;
                            }

                            job.CurrentBlockCursorOffset = winStart + safeLen;
                            job.LastCollectedParaEndOffset = job.CurrentBlockCursorOffset;
                            if (sw.ElapsedMilliseconds >= budgetMs)
                                return false;
                            continue;
                        }
                    }

                    // Fast Path 2B: Non-Myanmar 4KB table/field window skip (skips 100+ English/number/empty cells in 1-2 COM calls!)
                    bool windowHasTracked = docHasPriorUnderlines &&
                        _underlineManager.HasTrackedInSpanForDocument(job.Document, winStart, rawWinEnd, job.CurrentStorySlotId);
                    if (!windowHasTracked && !ContainsMyanmarOrZawgyiCandidate(winText))
                    {
                        if (rawWinEnd >= job.CurrentStoryEndOffset)
                        {
                            job.CurrentBlockCursorOffset = job.CurrentStoryEndOffset;
                            break;
                        }

                        try
                        {
                            Word.Range tailProbe = (job.CurrentStorySlotId == 0 && !job.CurrentContainerIsShape)
                                ? job.Document.Range(rawWinEnd, rawWinEnd)
                                : job.CurrentStoryRange.Duplicate;
                            if (job.CurrentStorySlotId != 0 || job.CurrentContainerIsShape)
                                tailProbe.SetRange(rawWinEnd, rawWinEnd);

                            Word.Range tailPara = tailProbe.Paragraphs[1].Range;
                            int tailEnd = tailPara.End;
                            string tailText = tailPara.Text ?? string.Empty;
                            bool tailTracked = docHasPriorUnderlines &&
                                _underlineManager.HasTrackedInSpanForDocument(job.Document, rawWinEnd, tailEnd, job.CurrentStorySlotId);
                            if (tailEnd > winStart && !tailTracked && !ContainsMyanmarOrZawgyiCandidate(tailText))
                            {
                                for (int k = 0; k < winText.Length; k++)
                                {
                                    if (winText[k] == '\r')
                                        job.RunningParagraphNumber++;
                                }
                                job.CurrentBlockCursorOffset = tailEnd;
                                job.LastCollectedParaEndOffset = tailEnd;
                                if (sw.ElapsedMilliseconds >= budgetMs)
                                    return false;
                                continue;
                            }
                        }
                        catch { }
                    }

                    // Path 2C: Local 4KB forward IEnumerator walk (bounded to ~30-120 local paragraphs, O(1) per hop!)
                    int maxParaEndSeen = rawWinEnd;
                    try
                    {
                        Word.Paragraphs localParas = winRange.Paragraphs;
                        foreach (Word.Paragraph para in localParas)
                        {
                            try
                            {
                                Word.Range r = para.Range;
                                int pStart = r.Start;
                                int pEnd = r.End;
                                if (pEnd > maxParaEndSeen)
                                    maxParaEndSeen = pEnd;

                                if (pEnd <= job.LastCollectedParaEndOffset)
                                    continue;

                                int pNum = job.RunningParagraphNumber++;
                                job.LastCollectedParaEndOffset = pEnd;

                                string rawBeforeClean = r.Text ?? string.Empty;
                                bool hasMyanmar = ContainsMyanmarOrZawgyiCandidate(rawBeforeClean);
                                bool hasPriorInPara = docHasPriorUnderlines &&
                                    _underlineManager.HasTrackedInSpanForDocument(job.Document, pStart, pEnd, job.CurrentStorySlotId);

                                if (!hasMyanmar && !hasPriorInPara)
                                    continue;

                                string raw = CleanWordControlChars(rawBeforeClean);
                                if (!string.IsNullOrWhiteSpace(raw))
                                {
                                    bool inTable = rawBeforeClean.IndexOf('\a') >= 0;
                                    job.Snapshots.Add(new ParagraphSnapshot
                                    {
                                        StoryType = storyType,
                                        StorySlotId = job.CurrentStorySlotId,
                                        StoryContainerRange = containerRef,
                                        StoryName = GetFriendlyStoryName(storyType, inTable, job.CurrentContainerIsShape),
                                        ParagraphIndex = pNum,
                                        ParagraphRange = null,
                                        StartOffset = pStart,
                                        EndOffset = pEnd,
                                        RawText = raw,
                                        NeedsNlpCheck = hasMyanmar
                                    });
                                }
                            }
                            catch { }
                        }
                    }
                    catch { }

                    job.CurrentBlockCursorOffset = Math.Max(winStart + 1, maxParaEndSeen);
                    if (sw.ElapsedMilliseconds >= budgetMs)
                        return false;
                }

                AdvanceNextStoryRangeSafe(job, storyType);

                if (sw.ElapsedMilliseconds >= budgetMs)
                    return false;
            }

            return true;
        }

        private static bool TryCollectPlainStoryFast(
            Word.Range storyRange,
            Word.WdStoryType storyType,
            int storySlotId,
            Word.Range? storyContainerRange,
            bool isShapeOverride,
            List<ParagraphSnapshot> output)
        {
            try
            {
                if (storyRange.Tables.Count > 0 ||
                    storyRange.Fields.Count > 0 ||
                    storyRange.Hyperlinks.Count > 0 ||
                    storyRange.Footnotes.Count > 0 ||
                    storyRange.Endnotes.Count > 0 ||
                    storyRange.InlineShapes.Count > 0)
                {
                    return false;
                }

                int storyStart = storyRange.Start;
                int storyEnd = storyRange.End;
                string fullText = storyRange.Text ?? string.Empty;

                // Confirm exact 1:1 story-character-to-UTF16 alignment before using pure C# paragraph splitting
                if (fullText.Length == 0)
                    return true;
                if ((storyEnd - storyStart) != fullText.Length || fullText.IndexOf('\a') >= 0)
                    return false;

                string storyLabel = GetFriendlyStoryName(storyType, inTable: false, isShapeOverride);
                int pIndex = 1;
                int segStart = 0;
                int len = fullText.Length;

                for (int i = 0; i < len; i++)
                {
                    if (fullText[i] == '\r')
                    {
                        int segEndExclusive = i + 1; // Include trailing '\r' to match Word Paragraph.Range.End
                        AppendFastParagraphSlice(fullText, storyStart, segStart, segEndExclusive, storyType, storySlotId, storyContainerRange, storyLabel, pIndex, output);
                        pIndex++;
                        segStart = segEndExclusive;
                    }
                }

                if (segStart < len)
                {
                    AppendFastParagraphSlice(fullText, storyStart, segStart, len, storyType, storySlotId, storyContainerRange, storyLabel, pIndex, output);
                }

                return true;
            }
            catch
            {
                return false;
            }
        }

        private static void AppendFastParagraphSlice(
            string fullStoryText,
            int storyStartOffset,
            int sliceStart,
            int sliceEndExclusive,
            Word.WdStoryType storyType,
            int storySlotId,
            Word.Range? storyContainerRange,
            string storyLabel,
            int paragraphIndex,
            List<ParagraphSnapshot> output)
        {
            int sliceLen = sliceEndExclusive - sliceStart;
            if (sliceLen <= 0)
                return;

            // Quick non-allocating whitespace check before slicing
            bool hasNonWs = false;
            bool hasMyanmar = false;
            for (int k = sliceStart; k < sliceEndExclusive; k++)
            {
                char ch = fullStoryText[k];
                if (ch != '\r' && ch != '\n' && ch != '\v' && ch != '\f' && !char.IsWhiteSpace(ch))
                {
                    hasNonWs = true;
                    if ((ch >= '\u1000' && ch <= '\u109F') || (ch >= '\uAA60' && ch <= '\uAA7F'))
                    {
                        hasMyanmar = true;
                        break;
                    }
                }
            }

            if (!hasNonWs)
                return;

            if (!hasMyanmar)
            {
                // Finish scanning rest of slice for Myanmar script if we broke early on ASCII
                for (int k = sliceStart; k < sliceEndExclusive; k++)
                {
                    char ch = fullStoryText[k];
                    if ((ch >= '\u1000' && ch <= '\u109F') || (ch >= '\uAA60' && ch <= '\uAA7F'))
                    {
                        hasMyanmar = true;
                        break;
                    }
                }
            }

            string rawSlice = CleanWordControlChars(fullStoryText.Substring(sliceStart, sliceLen));
            output.Add(new ParagraphSnapshot
            {
                StoryType = storyType,
                StorySlotId = storySlotId,
                StoryContainerRange = storyContainerRange,
                StoryName = storyLabel,
                ParagraphIndex = paragraphIndex,
                ParagraphRange = null,
                StartOffset = storyStartOffset + sliceStart,
                EndOffset = storyStartOffset + sliceEndExclusive,
                RawText = rawSlice,
                NeedsNlpCheck = hasMyanmar
            });
        }

        private void SafeBeginInvokeOnSta(Action action)
        {
            if (_staMarshaller == null || _staMarshaller.IsDisposed || !_staMarshaller.IsHandleCreated)
                return;

            try
            {
                _staMarshaller.BeginInvoke(action);
            }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }

        private List<ProofingIssue> CheckTextCrashSafe(string rawText)
        {
            try
            {
                return _engine.CheckText(rawText);
            }
            catch (OutOfMemoryException)
            {
                _engine.TrimMemoryCaches(aggressive: true);
                GC.Collect(1, GCCollectionMode.Optimized, blocking: false);
                return new List<ProofingIssue>(0);
            }
        }

        private void PostProgressFromBackground(int generation, int percent, string statusText)
        {
            if (generation != Volatile.Read(ref _scanGeneration))
                return;

            SafeBeginInvokeOnSta(() =>
            {
                if (generation == Volatile.Read(ref _scanGeneration))
                {
                    ScanProgressChanged?.Invoke(percent, statusText);
                }
            });
        }

        private void LaunchBackgroundNlpAndUnderline(
            Word.Document doc,
            int generation,
            List<ParagraphSnapshot> snapshots,
            List<(int SlotId, Word.WdStoryType StoryType, Word.Range ContainerRange)> collectedContainers,
            int caretFocusOffset,
            bool wasPartialAutoScan,
            int totalDocChars)
        {
            Task.Run(() =>
            {
                try
                {
                    if (generation != Volatile.Read(ref _scanGeneration))
                        return;

                    EcoPerformanceGovernor.MaybeTrimUnderMemoryPressure(() => _engine.TrimMemoryCaches(aggressive: true));

                    int count = snapshots.Count;
                    bool isLargeFile = EcoPerformanceGovernor.IsLargeWordDocument(count, totalDocChars);
                    EcoRuntimeBudgets budgets = EcoPerformanceGovernor.ComputeBudgets(isLargeFile);
                    int maxIssueCap = wasPartialAutoScan
                        ? budgets.MaxIssuesPerFullScan
                        : EcoPerformanceGovernor.DefaultWordTrueCountIssueCap;

                    // On explicit user-initiated Full Scan, use multi-core NLP on capable CPUs unless user explicitly forced Eco AlwaysOn,
                    // while still keeping Eco's safe visual underline cap (80) so Word's UI stays 60 FPS smooth!
                    bool allowMultiCoreExplicitScan = !wasPartialAutoScan &&
                        EcoPerformanceGovernor.CurrentPreference != EcoModePreference.AlwaysOn &&
                        !EcoPerformanceGovernor.Hardware.IsLowSpecHardware;
                    int effectiveWorkers = allowMultiCoreExplicitScan
                        ? Math.Max(budgets.MaxBackgroundWorkers, Math.Min(Environment.ProcessorCount / 2, 4))
                        : budgets.MaxBackgroundWorkers;
                    int effectiveMicroYield = allowMultiCoreExplicitScan ? 0 : budgets.MicroYieldEveryItems;
                    bool useLowPrio = allowMultiCoreExplicitScan ? false : budgets.UseLowPriorityThreads;

                    bool wasIssueCapReached = false;
                    var issuesPerParagraph = new List<ProofingIssue>[count];

                    EcoPerformanceGovernor.ExecuteWithGentlePriority(useLowPrio, () =>
                    {
                        long lastProgressTick = Environment.TickCount;
                        int runningIssues = 0;

                        if (count >= 32 && effectiveWorkers > 1 && !wasPartialAutoScan)
                        {
                            int completedCount = 0;
                            Parallel.For(
                                0,
                                count,
                                new ParallelOptions { MaxDegreeOfParallelism = effectiveWorkers },
                                (idx, loopState) =>
                                {
                                    if (generation != Volatile.Read(ref _scanGeneration))
                                    {
                                        loopState.Stop();
                                        return;
                                    }
                                    if (Volatile.Read(ref runningIssues) >= maxIssueCap)
                                    {
                                        wasIssueCapReached = true;
                                        loopState.Stop();
                                        return;
                                    }

                                    var snap = snapshots[idx];
                                    var found = snap.NeedsNlpCheck
                                        ? CheckTextCrashSafe(snap.RawText)
                                        : new List<ProofingIssue>(0);
                                    issuesPerParagraph[idx] = found;

                                    if (found.Count > 0)
                                    {
                                        int totalNow = Interlocked.Add(ref runningIssues, found.Count);
                                        if (totalNow >= maxIssueCap)
                                        {
                                            wasIssueCapReached = true;
                                        }
                                    }

                                    int done = Interlocked.Increment(ref completedCount);
                                    if ((done & 255) == 0)
                                    {
                                        EcoPerformanceGovernor.MaybeTrimUnderMemoryPressure(() => _engine.TrimMemoryCaches(aggressive: true));
                                    }

                                    long nowTick = Environment.TickCount;
                                    long prevTick = Interlocked.Read(ref lastProgressTick);
                                    if (nowTick - prevTick >= 120 && Interlocked.CompareExchange(ref lastProgressTick, nowTick, prevTick) == prevTick)
                                    {
                                        int pct = 24 + (done * 56) / Math.Max(1, count);
                                        int dispPct = Math.Min(99, (done * 100) / Math.Max(1, count));
                                        PostProgressFromBackground(generation, Math.Min(80, pct), UiLocalizer.Pick($"Checking spelling & grammar... {dispPct}%", $"စာလုံးပေါင်း စစ်ဆေးနေသည်... {dispPct}%"));
                                    }
                                });
                        }
                        else
                        {
                            int nlpChecked = 0;
                            for (int idx = 0; idx < count; idx++)
                            {
                                if (generation != Volatile.Read(ref _scanGeneration))
                                    return;

                                if (runningIssues >= maxIssueCap)
                                {
                                    wasIssueCapReached = true;
                                    break;
                                }

                                var snap = snapshots[idx];
                                if (snap.NeedsNlpCheck)
                                {
                                    nlpChecked++;
                                    EcoPerformanceGovernor.MaybeMicroYield(nlpChecked, effectiveMicroYield);
                                    if ((nlpChecked & 255) == 0)
                                    {
                                        EcoPerformanceGovernor.MaybeTrimUnderMemoryPressure(() => _engine.TrimMemoryCaches(aggressive: true));
                                    }
                                    var found = CheckTextCrashSafe(snap.RawText);
                                    issuesPerParagraph[idx] = found;
                                    runningIssues += found.Count;
                                }
                                else
                                {
                                    issuesPerParagraph[idx] = new List<ProofingIssue>(0);
                                }

                                long nowTick = Environment.TickCount;
                                if (!wasPartialAutoScan && count >= 32 && nowTick - lastProgressTick >= 120)
                                {
                                    lastProgressTick = nowTick;
                                    int pct = 24 + ((idx + 1) * 56) / Math.Max(1, count);
                                    int dispPct = ((idx + 1) * 100) / Math.Max(1, count);
                                    PostProgressFromBackground(generation, Math.Min(80, pct), UiLocalizer.Pick($"Checking spelling & grammar... {dispPct}%", $"စာလုံးပေါင်း စစ်ဆေးနေသည်... {dispPct}%"));
                                }
                            }
                        }
                    });

                    if (generation != Volatile.Read(ref _scanGeneration))
                        return;

                    int existingIssueSum = 0;
                    for (int i = 0; i < count; i++)
                    {
                        if (issuesPerParagraph[i] == null)
                            issuesPerParagraph[i] = new List<ProofingIssue>(0);
                        existingIssueSum += issuesPerParagraph[i].Count;
                    }

                    List<string>? consistencySummaries = null;
                    if (!wasPartialAutoScan && !wasIssueCapReached && count >= 2)
                    {
                        var paraTexts = new string[count];
                        for (int i = 0; i < count; i++)
                            paraTexts[i] = snapshots[i].RawText ?? string.Empty;

                        consistencySummaries = DocumentConsistencyAnalyzer.ReconcileAndAnalyzeWordParagraphs(
                            paraTexts,
                            issuesPerParagraph,
                            _engine.StyleMode,
                            _engine.Trie,
                            maxConsistencyIssuesToAdd: Math.Max(0, Math.Min(64, maxIssueCap - existingIssueSum)));
                    }

                    var analyzed = new List<(ParagraphSnapshot Snap, List<ProofingIssue> Issues)>(count);
                    var allIssuesFlat = new List<ProofingIssue>(Math.Min(1024, count * 2));
                    // Bound quality-analyzer text builder on massive documents so weak PCs never allocate giant strings on LOH
                    int maxQualityTextChars = budgets.IsEcoActive ? 120_000 : 380_000;
                    var plainTextBuilder = new StringBuilder(Math.Min(maxQualityTextChars, count * 64));
                    int collectedCapRemaining = maxIssueCap;
                    int totalHiddenZwsp = 0;

                    for (int i = 0; i < count; i++)
                    {
                        var snap = snapshots[i];
                        totalHiddenZwsp += MyanmarZwspToolkit.CountZeroWidthChars(snap.RawText);
                        var rawIssues = issuesPerParagraph[i] ?? new List<ProofingIssue>(0);
                        List<ProofingIssue> issues;
                        if (rawIssues.Count > collectedCapRemaining)
                        {
                            issues = rawIssues.GetRange(0, Math.Max(0, collectedCapRemaining));
                            collectedCapRemaining = 0;
                            wasIssueCapReached = true;
                        }
                        else
                        {
                            issues = rawIssues;
                            collectedCapRemaining -= rawIssues.Count;
                        }

                        if (plainTextBuilder.Length < maxQualityTextChars)
                        {
                            plainTextBuilder.AppendLine(snap.RawText);
                        }
                        if (issues.Count > 0)
                            allIssuesFlat.AddRange(issues);
                        analyzed.Add((snap, issues));
                    }

                    if (generation != Volatile.Read(ref _scanGeneration))
                        return;

                    DocumentQualityReport qualityReport = DocumentQualityAnalyzer.Analyze(
                        plainTextBuilder.ToString(),
                        allIssuesFlat,
                        _engine,
                        consistencySummaries);

                    int underlineCap = budgets.WordVisualUnderlineCap;

                    // Prioritize paragraphs closest to the user's viewport/caret first so visible errors get underlined immediately!
                    int[] order = new int[count];
                    for (int i = 0; i < count; i++)
                        order[i] = i;

                    if (count > underlineCap / 2 && caretFocusOffset > 0)
                    {
                        Array.Sort(order, (a, b) =>
                        {
                            var sa = analyzed[a].Snap;
                            var sb = analyzed[b].Snap;
                            int pa = sa.StoryType == Word.WdStoryType.wdMainTextStory ? Math.Abs(sa.StartOffset - caretFocusOffset) : 1_000_000 + a;
                            int pb = sb.StoryType == Word.WdStoryType.wdMainTextStory ? Math.Abs(sb.StartOffset - caretFocusOffset) : 1_000_000 + b;
                            int cmp = pa.CompareTo(pb);
                            return cmp != 0 ? cmp : a.CompareTo(b);
                        });
                    }

                    var outcomeMeta = new WordScanOutcomeMetadata
                    {
                        IsEcoActive = budgets.IsEcoActive,
                        WasPartialAutoScan = wasPartialAutoScan,
                        WasIssueCapReached = wasIssueCapReached,
                        WasCancelled = false,
                        ScannedParagraphCount = count,
                        TotalDocumentChars = totalDocChars,
                        HiddenZeroWidthCount = totalHiddenZwsp
                    };

                    SafeBeginInvokeOnSta(() =>
                    {
                        if (generation != Volatile.Read(ref _scanGeneration))
                            return;

                        UpdateEcoActiveState(budgets.IsEcoActive);

                        // On full-document scans, strip all prior/saved temporary wavy underlines cleanly up front
                        // (while 100% preserving user wdUnderlineSingle / wdUnderlineDouble headings!).
                        if (!outcomeMeta.WasPartialAutoScan)
                        {
                            _underlineManager.StripAllProofingUnderlines(doc, clearTrackingList: true);
                        }
                        else
                        {
                            _underlineManager.HealPreExistingBakedWavyUnderlinesOnce(doc);
                        }

                        // Pure O(1) managed check — immune to user wdUnderlineSingle headings or hyperlinks!
                        bool docHadZeroUnderlines = !_underlineManager.HasEverAppliedWavyUnderlines(doc);

                        var job = new PendingFullUnderlineJob
                        {
                            Generation = generation,
                            Document = doc,
                            Analyzed = analyzed,
                            ProcessingOrder = order,
                            BoundByParagraph = new List<DocumentProofingItem>?[count],
                            QualityReport = qualityReport,
                            DoneMap = new Dictionary<long, string>(count),
                            CollectedContainers = collectedContainers,
                            DocHadZeroUnderlinesAtStart = docHadZeroUnderlines,
                            VisualUnderlineCap = underlineCap,
                            OutcomeMetadata = outcomeMeta,
                            NextOrderCursor = 0
                        };

                        for (int ci = 0; ci < collectedContainers.Count; ci++)
                        {
                            var c = collectedContainers[ci];
                            if (c.ContainerRange != null)
                                job.StoryBaseRangesBySlot[c.SlotId] = c.ContainerRange;
                        }

                        if (analyzed.Count <= ImmediateUnderlineParagraphThreshold)
                        {
                            ProcessUnderlineJobChunk(job, analyzed.Count, budgetMs: 40);
                            if (job.NextOrderCursor >= job.ProcessingOrder.Length)
                            {
                                FinalizeCompletedUnderlineJob(job);
                            }
                            else
                            {
                                _activeUnderlineJob = job;
                                _underlineChunkTimer.Start();
                            }
                        }
                        else
                        {
                            _activeUnderlineJob = job;
                            int sliceMs = budgets.IsEcoActive ? 6 : MaxUnderlineChunkWallMs;
                            ProcessUnderlineJobChunk(job, UnderlineParagraphsPerChunk, sliceMs);
                            if (job.NextOrderCursor >= job.ProcessingOrder.Length)
                            {
                                CancelActiveJobs();
                                FinalizeCompletedUnderlineJob(job);
                            }
                            else
                            {
                                ScanProgressChanged?.Invoke(84, UiLocalizer.Pick("⏳ Applying proofing underlines...", "⏳ မျဉ်းတားမှတ်သားနေသည်..."));
                                _underlineChunkTimer.Start();
                            }
                        }
                    });
                }
                catch (OutOfMemoryException)
                {
                    Interlocked.CompareExchange(ref _activeBackgroundNlpGeneration, 0, generation);
                    _engine.TrimMemoryCaches(aggressive: true);
                    GC.Collect(1, GCCollectionMode.Optimized, blocking: false);
                }
                catch
                {
                    Interlocked.CompareExchange(ref _activeBackgroundNlpGeneration, 0, generation);
                }
            });
        }

        private void OnUnderlineChunkTimerTick(object? sender, EventArgs e)
        {
            var job = _activeUnderlineJob;
            if (job == null || job.Generation != Volatile.Read(ref _scanGeneration))
            {
                _underlineChunkTimer.Stop();
                _activeUnderlineJob = null;
                return;
            }

            try
            {
                int sliceMs = job.OutcomeMetadata.IsEcoActive ? 6 : MaxUnderlineChunkWallMs;
                ProcessUnderlineJobChunk(job, UnderlineParagraphsPerChunk, sliceMs);
                if (job.NextOrderCursor >= job.ProcessingOrder.Length)
                {
                    _underlineChunkTimer.Stop();
                    _activeUnderlineJob = null;
                    FinalizeCompletedUnderlineJob(job);
                }
                else
                {
                    int pct = 80 + (job.NextOrderCursor * 19) / Math.Max(1, job.ProcessingOrder.Length);
                    int cappedPct = Math.Min(99, pct);
                    ScanProgressChanged?.Invoke(cappedPct, UiLocalizer.Pick($"⏳ Applying proofing underlines... {cappedPct}%", $"⏳ မျဉ်းတားမှတ်သားနေသည်... {cappedPct}%"));
                }
            }
            catch
            {
                _underlineChunkTimer.Stop();
                _activeUnderlineJob = null;
                Interlocked.CompareExchange(ref _activeBackgroundNlpGeneration, 0, job.Generation);
            }
        }

        private bool TrySkipZeroComParagraph(PendingFullUnderlineJob job, int paraIdx, ParagraphSnapshot snap, List<ProofingIssue> issues, int underlineCap)
        {
            bool hasTrackedInPara = !job.DocHadZeroUnderlinesAtStart &&
                                    _underlineManager.HasTrackedInSpanForDocument(job.Document, snap.StartOffset, snap.EndOffset, snap.StorySlotId);

            // Fast zero-COM skip for clean paragraphs whenever no prior add-in wavy underline exists in this paragraph!
            if (issues.Count == 0 && !hasTrackedInPara)
            {
                return true;
            }

            // Fast zero-COM unbound creation once document hits the live wavy underline cap (80 in Eco Mode, 450 standard)!
            if (issues.Count > 0 &&
                !hasTrackedInPara &&
                _underlineManager.GetTrackedCountForDocument(job.Document) >= underlineCap)
            {
                job.BoundByParagraph[paraIdx] = SafeUnderlineManager.CreateUnboundProofingItems(
                    snap.StoryName,
                    snap.StoryType,
                    snap.ParagraphIndex,
                    snap.StartOffset,
                    snap.EndOffset,
                    snap.RawText,
                    issues,
                    snap.StorySlotId,
                    snap.StoryContainerRange);
                return true;
            }

            return false;
        }

        private void ProcessUnderlineJobChunk(PendingFullUnderlineJob job, int maxComParagraphs, int budgetMs)
        {
            if (job.NextOrderCursor >= job.ProcessingOrder.Length)
                return;

            int underlineCap = Math.Max(10, job.VisualUnderlineCap);

            // Pre-drain clean / capped paragraphs in pure C# so 100% clean chunks never toggle ScreenUpdating or open UndoRecord!
            while (job.NextOrderCursor < job.ProcessingOrder.Length)
            {
                if (job.Generation != Volatile.Read(ref _scanGeneration))
                    return;

                int peekParaIdx = job.ProcessingOrder[job.NextOrderCursor];
                var (peekSnap, peekIssues) = job.Analyzed[peekParaIdx];
                if (TrySkipZeroComParagraph(job, peekParaIdx, peekSnap, peekIssues, underlineCap))
                {
                    job.DoneMap[MakeSlotOffsetKey(peekSnap.StorySlotId, peekSnap.StartOffset)] = peekSnap.RawText;
                    job.NextOrderCursor++;
                    continue;
                }
                break;
            }

            if (job.NextOrderCursor >= job.ProcessingOrder.Length)
                return;

            var sw = Stopwatch.StartNew();
            int comTouched = 0;

            _underlineManager.ExecuteInSharedProofingBatch(job.Document, () =>
            {
                while (job.NextOrderCursor < job.ProcessingOrder.Length)
                {
                    if (job.Generation != Volatile.Read(ref _scanGeneration))
                        return;

                    int paraIdx = job.ProcessingOrder[job.NextOrderCursor];
                    var (snap, issues) = job.Analyzed[paraIdx];
                    job.DoneMap[MakeSlotOffsetKey(snap.StorySlotId, snap.StartOffset)] = snap.RawText;

                    if (TrySkipZeroComParagraph(job, paraIdx, snap, issues, underlineCap))
                    {
                        job.NextOrderCursor++;
                        continue;
                    }

                    Word.Range? paraRange = snap.ParagraphRange ?? TrySliceStoryRange(job, snap);
                    if (paraRange != null)
                    {
                        bool canUnderline = _underlineManager.GetTrackedCountForDocument(job.Document) < underlineCap;
                        var bound = _underlineManager.BindAndUnderlineRangeIssues(
                            job.Document,
                            paraRange,
                            snap.StoryName,
                            snap.ParagraphIndex,
                            issues,
                            insideSharedBatch: true,
                            applyVisualUnderline: canUnderline,
                            preloadedCleanText: snap.RawText,
                            storyType: snap.StoryType,
                            knownDocHasNoUnderlines: job.DocHadZeroUnderlinesAtStart ? true : (bool?)null,
                            maxLiveUnderlines: underlineCap,
                            allowResidualWavyScrub: false,
                            storySlotId: snap.StorySlotId,
                            storyContainerRange: snap.StoryContainerRange);

                        if (bound.Count > 0)
                        {
                            job.BoundByParagraph[paraIdx] = bound;
                        }
                        comTouched++;
                    }

                    job.NextOrderCursor++;

                    if (comTouched >= maxComParagraphs || sw.ElapsedMilliseconds >= budgetMs)
                        break;
                }
            });
        }

        private static Word.Range? TrySliceStoryRange(
            PendingFullUnderlineJob job,
            ParagraphSnapshot snap)
        {
            if (snap.EndOffset <= snap.StartOffset)
                return null;

            try
            {
                Word.Range? baseRange = snap.StoryContainerRange;
                if (baseRange == null && !job.StoryBaseRangesBySlot.TryGetValue(snap.StorySlotId, out baseRange))
                {
                    baseRange = snap.StorySlotId == 0 && snap.StoryType == Word.WdStoryType.wdMainTextStory
                        ? job.Document.Content
                        : job.Document.StoryRanges[snap.StoryType];
                    if (baseRange != null)
                    {
                        job.StoryBaseRangesBySlot[snap.StorySlotId] = baseRange;
                    }
                }

                if (baseRange == null)
                    return null;

                Word.Range slice = baseRange.Duplicate;
                slice.SetRange(snap.StartOffset, snap.EndOffset);
                return slice;
            }
            catch
            {
                return null;
            }
        }

        private void FinalizeCompletedUnderlineJob(PendingFullUnderlineJob job)
        {
            if (job.Generation != Volatile.Read(ref _scanGeneration))
                return;

            Interlocked.CompareExchange(ref _activeBackgroundNlpGeneration, 0, job.Generation);

            var orderedBound = new List<DocumentProofingItem>(256);
            for (int i = 0; i < job.BoundByParagraph.Length; i++)
            {
                var list = job.BoundByParagraph[i];
                if (list != null && list.Count > 0)
                {
                    orderedBound.AddRange(list);
                }
            }

            SuppressWordBuiltInEnglishSquigglesOnMyanmarSpans(job);

            _lastParagraphTextByStart[job.Document] = job.DoneMap;
            if (job.CollectedContainers.Count > 0)
                _storyContainersByDoc[job.Document] = job.CollectedContainers;
            _documentIssuesCache[job.Document] = orderedBound;
            _documentQualityCache[job.Document] = job.QualityReport;
            _documentScanMeta[job.Document] = job.OutcomeMetadata;
            ScanCompleted?.Invoke(job.Document, orderedBound);
        }

        private void SuppressWordBuiltInEnglishSquigglesOnMyanmarSpans(PendingFullUnderlineJob job)
        {
            try
            {
                bool hasAnyMyanmarMain = false;
                bool hasAnyLatinMain = false;
                var pendingMyanmarSnaps = new List<ParagraphSnapshot>(96);

                for (int i = 0; i < job.Analyzed.Count; i++)
                {
                    var snap = job.Analyzed[i].Snap;
                    string txt = snap.RawText;
                    if (string.IsNullOrWhiteSpace(txt))
                        continue;

                    MyanmarProofingSpanExtractor.ClassifyMyanmarAndLatinPresence(txt, out bool hasMyanmar, out bool hasLatin);
                    if (snap.StorySlotId == 0)
                    {
                        if (hasMyanmar) hasAnyMyanmarMain = true;
                        if (hasLatin) hasAnyLatinMain = true;
                    }

                    // Collect ALL paragraphs containing Myanmar script (both pure Burmese AND mixed Myanmar + English
                    // such as "4. Campaign တွင် ပါဝင်သူများ အနေဖြင့် Soundit Myanmar Tiktok Account အား...")!
                    if (hasMyanmar && pendingMyanmarSnaps.Count < 450 &&
                        !_underlineManager.HasNoProofSpanApplied(job.Document, snap.StorySlotId, snap.StartOffset, snap.EndOffset))
                    {
                        pendingMyanmarSnaps.Add(snap);
                    }
                }

                if (!hasAnyMyanmarMain && pendingMyanmarSnaps.Count == 0)
                    return;

                bool anyChanged = false;

                // Fast Path 1: Entire main story has Myanmar text and ZERO English/Latin letters -> 1 single O(1) COM call!
                if (!job.OutcomeMetadata.WasPartialAutoScan && hasAnyMyanmarMain && !hasAnyLatinMain)
                {
                    int docEnd = Math.Max(1, job.OutcomeMetadata.TotalDocumentChars);
                    if (!_underlineManager.HasNoProofSpanApplied(job.Document, 0, 0, docEnd))
                    {
                        _underlineManager.ExecuteInSharedProofingBatch(job.Document, () =>
                        {
                            try
                            {
                                if (_underlineManager.SuppressBuiltInEnglishSquigglesOnRangeOnce(
                                        job.Document, job.Document.Content, 0, 0, docEnd))
                                {
                                    anyChanged = true;
                                }
                            }
                            catch { }
                        });
                    }

                    // Also cover any non-main-story headers/footers/shapes
                    pendingMyanmarSnaps.RemoveAll(s => s.StorySlotId == 0);
                }

                // Fast Path 2: Mixed Myanmar + English document (and/or Headers/Footers/Shapes) ->
                // sets NoProofing = 1 on pure-Myanmar paragraphs in O(1) and strictly on Myanmar sub-spans inside mixed paragraphs
                // so English words ("Tiktok", "Thumainbayan", "Licencing") keep native English spellchecking!
                if (pendingMyanmarSnaps.Count > 0)
                {
                    int budgetMs = job.OutcomeMetadata.WasPartialAutoScan ? 20 : 55;
                    var sw = Stopwatch.StartNew();
                    _underlineManager.ExecuteInSharedProofingBatch(job.Document, () =>
                    {
                        for (int i = 0; i < pendingMyanmarSnaps.Count; i++)
                        {
                            var snap = pendingMyanmarSnaps[i];
                            Word.Range? r = snap.ParagraphRange ?? TrySliceStoryRange(job, snap);
                            if (r != null)
                            {
                                if (_underlineManager.SuppressBuiltInEnglishSquigglesOnMyanmarText(
                                        job.Document,
                                        r,
                                        snap.RawText,
                                        snap.StorySlotId,
                                        snap.StartOffset,
                                        snap.EndOffset))
                                {
                                    anyChanged = true;
                                }
                            }
                            if (sw.ElapsedMilliseconds >= budgetMs)
                                break;
                        }
                    });
                }

                if (_underlineManager.SilenceBuiltInWordProofingErrorsOnMyanmarTokens(job.Document))
                {
                    anyChanged = true;
                }

                if (anyChanged)
                {
                    _underlineManager.RefreshScreenAfterNoProofUpdate(job.Document);
                }
            }
            catch
            {
                // Ignore transient COM locks
            }
        }

        private static long MakeSlotOffsetKey(int storySlotId, int startOffset) =>
            (((long)storySlotId) << 32) | (uint)startOffset;

        private (int SlotId, Word.Range? ContainerRange, bool IsShapeContainer) ResolveLiveParagraphStorySlot(
            Word.Document doc,
            Word.Range paraRange,
            Word.WdStoryType storyType)
        {
            if (storyType == Word.WdStoryType.wdMainTextStory)
            {
                // Verify whether paraRange actually lives inside a floating Shape whose StoryType reported wdMainTextStory
                if (_storyContainersByDoc.TryGetValue(doc, out var knownMainCheck))
                {
                    for (int i = 0; i < knownMainCheck.Count; i++)
                    {
                        var c = knownMainCheck[i];
                        if (c.SlotId >= 3)
                        {
                            try
                            {
                                if (paraRange.InRange(c.ContainerRange))
                                    return (c.SlotId, c.ContainerRange, c.StoryType == Word.WdStoryType.wdTextFrameStory);
                            }
                            catch { }
                        }
                    }
                }
                return (0, null, false);
            }

            if (storyType == Word.WdStoryType.wdFootnotesStory)
            {
                Word.Range? fnRange = null;
                try { fnRange = doc.StoryRanges[Word.WdStoryType.wdFootnotesStory]; } catch { }
                return (1, fnRange, false);
            }

            if (storyType == Word.WdStoryType.wdEndnotesStory)
            {
                Word.Range? enRange = null;
                try { enRange = doc.StoryRanges[Word.WdStoryType.wdEndnotesStory]; } catch { }
                return (2, enRange, false);
            }

            if (_storyContainersByDoc.TryGetValue(doc, out var list))
            {
                for (int i = 0; i < list.Count; i++)
                {
                    var entry = list[i];
                    try
                    {
                        if (paraRange.InRange(entry.ContainerRange))
                            return (entry.SlotId, entry.ContainerRange, storyType == Word.WdStoryType.wdTextFrameStory);
                    }
                    catch { }
                }
            }
            else
            {
                list = new List<(int SlotId, Word.WdStoryType StoryType, Word.Range ContainerRange)>(8);
                _storyContainersByDoc[doc] = list;
            }

            int nextId = 3;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].SlotId >= nextId)
                    nextId = list[i].SlotId + 1;
            }

            Word.Range container = paraRange.Duplicate;
            try { container.WholeStory(); } catch { }
            list.Add((nextId, storyType, container));
            return (nextId, container, storyType == Word.WdStoryType.wdTextFrameStory);
        }

        private static bool ContainsMyanmarOrZawgyiCandidate(string text)
        {
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if ((c >= '\u1000' && c <= '\u109F') || (chIsExtendedMyanmar(c)))
                    return true;
            }
            return false;
        }

        private static bool chIsExtendedMyanmar(char c) => c >= '\uAA60' && c <= '\uAA7F';

        private static string GetFriendlyStoryName(Word.WdStoryType storyType, bool inTable, bool isShapeOverride = false)
        {
            if (inTable)
                return UiLocalizer.Pick("Table", "ဇယားကွက် (Table)");
            if (isShapeOverride)
                return UiLocalizer.Pick("Text Box", "စာသားဘောင် (Text Box)");

            switch (storyType)
            {
                case Word.WdStoryType.wdFootnotesStory:
                    return UiLocalizer.Pick("Footnote", "အောက်ခြေမှတ်စု (Footnote)");
                case Word.WdStoryType.wdEndnotesStory:
                    return UiLocalizer.Pick("Endnote", "စာဆုံးမှတ်စု (Endnote)");
                case Word.WdStoryType.wdTextFrameStory:
                    return UiLocalizer.Pick("Text Box", "စာသားဘောင် (Text Box)");
                case Word.WdStoryType.wdPrimaryHeaderStory:
                case Word.WdStoryType.wdFirstPageHeaderStory:
                case Word.WdStoryType.wdEvenPagesHeaderStory:
                    return UiLocalizer.Pick("Header", "စာမျက်နှာထိပ်စီး (Header)");
                case Word.WdStoryType.wdPrimaryFooterStory:
                case Word.WdStoryType.wdFirstPageFooterStory:
                case Word.WdStoryType.wdEvenPagesFooterStory:
                    return UiLocalizer.Pick("Footer", "စာမျက်နှာအောက်ခြေ (Footer)");
                default:
                    return UiLocalizer.Pick("Body", "စာကိုယ် (Body)");
            }
        }

        /// <summary>
        /// Replaces Word's end-of-cell marker (\r\a) with spaces of identical length so character offsets remain 1:1.
        /// </summary>
        private static string CleanWordControlChars(string text)
        {
            if (string.IsNullOrEmpty(text))
                return string.Empty;

            int firstCtrl = -1;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\a' || c == '\r' || c == '\v' || c == '\f')
                {
                    firstCtrl = i;
                    break;
                }
            }
            if (firstCtrl < 0)
                return text;

            char[] chars = text.ToCharArray();
            for (int i = firstCtrl; i < chars.Length; i++)
            {
                char c = chars[i];
                if (c == '\a' || c == '\r' || c == '\v' || c == '\f')
                {
                    chars[i] = ' ';
                }
            }
            return new string(chars);
        }

        public void Dispose()
        {
            Interlocked.Increment(ref _scanGeneration);
            _snapshotChunkTimer.Stop();
            _snapshotChunkTimer.Dispose();
            _underlineChunkTimer.Stop();
            _underlineChunkTimer.Dispose();
            _deferredFullScanTimer.Stop();
            _deferredFullScanTimer.Dispose();
            _liveTypingWatchTimer.Stop();
            _liveTypingWatchTimer.Dispose();
            _pasteDebounceTimer.Stop();
            _pasteDebounceTimer.Dispose();
            _debounceTimer.Stop();
            _debounceTimer.Dispose();
            _staMarshaller.Dispose();
        }
    }
}
