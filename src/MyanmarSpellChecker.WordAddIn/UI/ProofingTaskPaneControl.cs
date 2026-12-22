using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using MyanmarSpellChecker.Core.Dictionary;
using MyanmarSpellChecker.Core.Localization;
using MyanmarSpellChecker.Core.Models;
using MyanmarSpellChecker.Core.Nlp;
using MyanmarSpellChecker.Core.Official;
using MyanmarSpellChecker.Core.Performance;
using MyanmarSpellChecker.WordAddIn.Interop;

namespace MyanmarSpellChecker.WordAddIn.UI
{
    public enum IssueFilterMode
    {
        All,
        SpellingOnly,
        GrammarOnly,
        ContextOnly
    }

    public enum TaskPaneWorkspaceTab
    {
        Proofing,
        Dictionary,
        Toolkit,
        CustomWords
    }

    public enum DictionaryCategoryFilter
    {
        All,
        OfficialThatpon,
        AbidanMeaning,
        EncyclopediaKnowledge,
        SpecializedDomains,
        ProperNounsAndPlaces,
        ProverbsAndSayings
    }

    /// <summary>
    /// Enterprise High-DPI responsive Custom Task Pane UserControl for Microsoft Word.
    /// Uses 100% AutoSize rows, dynamic wrap widths, double-buffered scrolling, and native GDI Uniscribe/DirectWrite
    /// rendering (UseCompatibleTextRendering = false) so Pyidaungsu Myanmar script never clips at 100%–200% scaling.
    /// Provides a 3-Tab Workspace: (1) Proofing & Reasoning, (2) 84,500+ Dictionary & Proverbs, (3) Custom Words Manager.
    /// </summary>
    [ComVisible(true)]
    [Guid("B3A2C741-9D18-4E2A-8C55-1F7B8A9C2D33")]
    [ProgId("MyanmarSpellChecker.ProofingTaskPaneControl")]
    public sealed partial class ProofingTaskPaneControl : UserControl
    {
        private const string WrapTag = "DYNAMIC_WRAP";
        private const int EM_SETCUEBANNER = 0x1501;
        private const int WM_SETREDRAW = 0x000B;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        private void BeginCardsBatchUpdate()
        {
            if (_cardsPanel.IsHandleCreated)
            {
                try { SendMessage(_cardsPanel.Handle, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero); } catch { }
            }
            _cardsPanel.SuspendLayout();
        }

        private void EndCardsBatchUpdate()
        {
            _cardsPanel.ResumeLayout(true);
            if (_cardsPanel.IsHandleCreated)
            {
                try
                {
                    SendMessage(_cardsPanel.Handle, WM_SETREDRAW, new IntPtr(1), IntPtr.Zero);
                    _cardsPanel.Invalidate(true);
                }
                catch { }
            }
        }

        private sealed class BufferedFlowLayoutPanel : FlowLayoutPanel
        {
            public BufferedFlowLayoutPanel()
            {
                DoubleBuffered = true;
                ResizeRedraw = true;
            }
        }

        // Cached shared GDI fonts (disposed cleanly with UserControl to prevent GDI font handle leaks)
        private readonly Font _fontBrandTitle = UiFontCache.CreateOwnedMyanmar(10.2F, FontStyle.Bold);
        private readonly Font _fontBrandStats = UiFontCache.CreateOwnedMyanmar(8.2F, FontStyle.Regular);
        private readonly Font _fontTabActive = UiFontCache.CreateOwnedMyanmar(8.8F, FontStyle.Bold);
        private readonly Font _fontTabNormal = UiFontCache.CreateOwnedMyanmar(8.8F, FontStyle.Regular);
        private readonly Font _fontCardDiff = UiFontCache.CreateOwnedMyanmar(10.5F, FontStyle.Bold);
        private readonly Font _fontCardWord = UiFontCache.CreateOwnedMyanmar(10.5F, FontStyle.Bold);
        private readonly Font _fontBody = UiFontCache.CreateOwnedMyanmar(9F, FontStyle.Regular);
        private readonly Font _fontBodyBold = UiFontCache.CreateOwnedMyanmar(9F, FontStyle.Bold);
        private readonly Font _fontSuggest = UiFontCache.CreateOwnedMyanmar(9.3F, FontStyle.Bold);
        private readonly Font _fontSmall = UiFontCache.CreateOwnedMyanmar(8.4F, FontStyle.Regular);
        private readonly Font _fontSmallBold = UiFontCache.CreateOwnedMyanmar(8.4F, FontStyle.Bold);
        private readonly Font _fontInput = UiFontCache.CreateOwnedMyanmar(9.8F, FontStyle.Regular);

        private readonly ToolTip _toolTip = new ToolTip { InitialDelay = 350, ReshowDelay = 200 };
        private readonly Timer _searchDebounceTimer;
        private readonly Timer _toastTimer;

        // Top Navigation & Brand Controls
        private readonly Label _lblBrandTitle;
        private readonly Label _lblLexiconStats;
        private readonly Button _btnLangToggle;
        private readonly Button _btnEcoMode;
        private readonly Button _btnAboutLic;
        private readonly Button _btnSlimHeader;
        private bool _isSlimHeader;
        private readonly Button _btnTabProofing;
        private readonly Button _btnTabDictionary;
        private readonly Button _btnTabToolkit;
        private readonly Button _btnTabCustom;

        // Contextual Workspace Sub-Toolbars
        private readonly TableLayoutPanel _proofingToolbar;
        private readonly TableLayoutPanel _styleGrid;
        private readonly TableLayoutPanel _actionStrip;
        private readonly TableLayoutPanel _summaryAndReportRow;
        private readonly TableLayoutPanel _pnlStickyDockedBar;
        private readonly Label _lblDockedTitle;
        private readonly Button _btnDockedApply;
        private readonly TableLayoutPanel _dictionaryToolbar;
        private readonly TableLayoutPanel _toolkitToolbar;
        private readonly TableLayoutPanel _customToolbar;

        // Proofing Toolbar Controls
        private readonly Button _btnStyleCasual;
        private readonly Button _btnStyleGeneral;
        private readonly Button _btnStyleFormal;
        private readonly Label _lblStyleHint;
        private readonly Button _btnScanAll;
        private readonly Button _btnScanSelection;
        private readonly Button _btnFixAll;
        private readonly Button _btnClearLines;
        private readonly Button _btnFilterAll;
        private readonly Button _btnFilterSpelling;
        private readonly Button _btnFilterGrammar;
        private readonly Button _btnFilterContext;
        private readonly Button _btnPrevIssue;
        private readonly Button _btnNextIssue;
        private readonly TableLayoutPanel _pnlScanProgress;
        private readonly Label _lblScanProgress;
        private readonly Button _btnStopScan;
        private readonly Label _lblSummary;
        private readonly Button _btnExportReport;
        private readonly ContextMenuStrip _proofingReportMenu;
        private readonly ContextMenuStrip _ecoModeMenu;
        private readonly Panel _pnlToast;
        private readonly Label _lblToast;

        // Dictionary Toolbar Controls
        private readonly TextBox _txtDictionarySearch;
        private readonly Button _btnLookupSelection;
        private readonly Button _btnClearSearch;
        private readonly Button _btnDictBack;
        private readonly Button _btnDictForward;
        private readonly Button _btnDictSaved;
        private readonly Button _btnDictCatAll;
        private readonly Button _btnDictCatThatpon;
        private readonly Button _btnDictCatAbidan;
        private readonly Button _btnDictCatEncyc;
        private readonly Button _btnDictCatDomain;
        private readonly Button _btnDictCatPropn;
        private readonly Button _btnDictCatProverb;
        private readonly Label _lblDictSummary;

        // Toolkit State & Controls
        private readonly Label _lblToolkitSummary;
        private DocumentQualityReport? _latestQualityReport;
        private OfficialStructureAuditResult? _latestOfficialAudit;
        private NumberConversionMode _numberMode = NumberConversionMode.BankingKyatLakh;
        private string _numberInputSample = "1,500,000";
        private string _rewriterInputSample = "ဒီနေ့ အစည်းအဝေးမှာ လုပ်ငန်းတွေနဲ့ ပတ်သက်ပြီး ဆွေးနွေးနေပါတယ်။ ဒါပေမယ့် အခက်အခဲတွေ မရှိပါဘူးလို့ တင်ပြပါတယ်။";
        private DateTime _selectedCalendarDate = DateTime.Today;
        private bool _toolkitSelectionOnly;

        // Custom Words Toolbar Controls
        private readonly TextBox _txtNewCustomWord;
        private readonly Button _btnAddCustomWord;
        private readonly Label _lblCustomSummary;

        // Main Scrollable Canvas
        private readonly BufferedFlowLayoutPanel _cardsPanel;

        // State
        private List<DocumentProofingItem> _allItems = new List<DocumentProofingItem>();
        private readonly Dictionary<DocumentProofingItem, Control> _cardByItem = new Dictionary<DocumentProofingItem, Control>();
        private DocumentProofingItem? _selectedItem;
        private int _stepperCursor = -1;
        private int _lastAppliedCardWidth = -1;
        private int _lastAppliedControlCount = -1;
        private int _lastAppliedEffectiveDpi;
        private bool _isScanning;
        private WordScanOutcomeMetadata? _lastScanOutcome;
        private TaskPaneWorkspaceTab _activeTab = TaskPaneWorkspaceTab.Proofing;
        private IssueFilterMode _currentFilter = IssueFilterMode.All;
        private DictionaryCategoryFilter _dictCategoryFilter = DictionaryCategoryFilter.All;
        private readonly List<string> _dictHistory = new List<string>();
        private int _dictHistoryIndex = -1;
        private bool _suppressDictHistoryPush;
        private bool _suppressSearchTextChanged;
        private bool _showingSavedBookmarksView;
        private ProofingStyleMode _currentStyleMode = ProofingStyleMode.GeneralStandard;
        private bool _isVisualUnderlineEnabled = true;
        private EcoModePreference _lastEcoPref = EcoModePreference.Auto;
        private bool _lastEcoActive;
        private bool _isEngineWarmingUp;
        private bool _hasLexiconStats;
        private int _lastWordCount;
        private int _lastOfficialCount;
        private int _lastRuleCount;
        private int _lastRefCount;
        private int _lastEncycCount;

        // Events wired by ThisAddIn
        public event Action? RequestFullDocumentScan;
        public event Action? RequestSelectionScan;
        public event Action? RequestCancelScan;
        public event Action? RequestCycleEcoMode;
        public event Action<EcoModePreference>? RequestSetEcoMode;
        public event Action? RequestToggleLanguage;
        public event Action<IssueFilterMode>? RequestFixAllIssues;
        public event Action? RequestUndoLastAction;
        public event Func<IReadOnlyDictionary<DocumentProofingItem, string>, int>? RequestApplyDockedBatch;
        public event Action<IReadOnlyList<FixPreviewEntry<DocumentProofingItem>>>? RequestPopOutDockedChecklist;
        public event Action<ProofingReportExportFormat>? RequestExportProofingReport;
        public event Action? RequestClearUnderlines;
        public event Action? RequestLicenseDialog;
        public event Action<ProofingStyleMode>? RequestChangeStyleMode;
        public event Action<DocumentProofingItem>? RequestSelectIssueInDocument;
        public event Action<DocumentProofingItem, string>? RequestApplySuggestion;
        public event Action<DocumentProofingItem>? RequestIgnoreOnce;
        public event Action<DocumentProofingItem>? RequestAddToDictionary;
        public event Func<string, List<DictionaryEntry>>? RequestDictionarySearch;
        public event Func<string, string>? RequestHomophoneSummary;
        public event Action<string>? RequestInsertWordAtCursor;
        public event Func<IReadOnlyList<string>>? RequestGetCustomWords;
        public event Func<string, bool>? RequestAddCustomWordManual;
        public event Func<string, bool>? RequestRemoveCustomWord;

        // Flagship V11/V12/V16 Toolkit, Official Suite & Smart Knowledge Dictionary Events
        public event Action<string, string>? RequestApplyBatchSuggestion;
        public event Action<bool>? RequestRewriteToOfficialStyle;
        public event Func<string, List<string>>? RequestGetSynonyms;
        public event Func<string, List<string>>? RequestGetAntonyms;
        public event Func<string, List<string>>? RequestGetCollocations;
        public event Func<IEnumerable<string>, List<DictionaryEntry>>? RequestGetBookmarkedEntries;
        public event Func<string, bool, bool, List<DictionaryEntry>>? RequestSearchReferenceCorpus;
        public event Func<List<DictionaryEntry>>? RequestGetFeaturedKnowledge;
        public event Func<List<DictionaryEntry>>? RequestGetFeaturedProverbs;
        public event Func<bool>? RequestIsDictionaryIndexReady;
        public event Func<bool>? RequestIsEngineReady;
        public event Func<long>? RequestGetEngineMutationVersion;
        public event Action? RequestPrewarmDictionary;
        public event Func<string>? RequestGetSelectedDocumentText;
        public event Action<bool>? RequestConvertLegacyFonts;
        public event Action<bool>? RequestRepairBrokenPdfText;
        public event Action? RequestPasteCleanClipboard;
        public event Action<bool, bool>? RequestFormatNumerals;
        public event Action<bool>? RequestFormatPunctuation;
        public event Action<bool>? RequestStripAllZwsp;
        public event Action<bool>? RequestInsertSmartWordWrapZwsp;
        public event Action<bool>? RequestToggleVisualUnderlines;
        public event Action<bool>? RequestRemoveAllWavyUnderlines;
        public event Action<OfficialTemplateKind, DateTime>? RequestInsertOfficialTemplate;

        public bool IsVisualUnderlineEnabled => _isVisualUnderlineEnabled;

        public void SetVisualUnderlineState(bool enabled)
        {
            if (_isVisualUnderlineEnabled == enabled)
                return;

            _isVisualUnderlineEnabled = enabled;
            if (_activeTab == TaskPaneWorkspaceTab.Proofing)
            {
                RefreshProofingCardsFull();
            }
            else if (_activeTab == TaskPaneWorkspaceTab.Toolkit)
            {
                RenderToolkitWorkspaceView();
            }
        }
        public event Func<DocumentQualityReport>? RequestRefreshQualityReport;
        public event Action? RequestExportAuditCertificate;
        public event Func<OfficialStructureAuditResult>? RequestValidateOfficialLetter;

        public ProofingTaskPaneControl()
        {
            AutoScaleMode = AutoScaleMode.Dpi;
            Size = new Size(430, 720);
            DoubleBuffered = true;
            BackColor = Color.FromArgb(243, 245, 249);
            Font = _fontBody;
            Dock = DockStyle.Fill;

            _searchDebounceTimer = new Timer { Interval = 140 };
            _searchDebounceTimer.Tick += (s, e) =>
            {
                _searchDebounceTimer.Stop();
                ExecuteDictionarySearchNow();
            };

            _toastTimer = new Timer { Interval = 4500 };
            _toastTimer.Tick += OnToastTimerTick;

            var rootLayout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 2,
                BackColor = Color.FromArgb(243, 245, 249),
                Margin = new Padding(0),
                Padding = new Padding(0)
            };
            rootLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            rootLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

            // ================= COMPACT HEADER + 4-TAB WORKSPACE BAR =================
            var headerShell = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1,
                RowCount = 7,
                BackColor = Color.White,
                Padding = new Padding(10, 8, 10, 8),
                Margin = new Padding(0, 0, 0, 2)
            };
            headerShell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            for (int r = 0; r < 7; r++)
            {
                headerShell.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            }
            headerShell.Paint += (s, e) =>
            {
                using (var pen = new Pen(Color.FromArgb(220, 226, 236), 1F))
                {
                    e.Graphics.DrawLine(pen, 0, headerShell.Height - 1, headerShell.Width, headerShell.Height - 1);
                }
            };

            // Row 0: Responsive 2-Tier Brand Header + Wrapping Quick-Action Pills
            // (Never places Percent title columns next to multiple AutoSize buttons, preventing narrow-pane vertical text crushing!)
            var brandRow = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1,
                RowCount = 3,
                Margin = new Padding(0, 0, 0, 5),
                Padding = new Padding(0)
            };
            brandRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            brandRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            brandRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            brandRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            _lblBrandTitle = new Label
            {
                Text = UiLocalizer.Pick("Myanmar Spell Checker", "မြန်မာစာ စာလုံးပေါင်းသတ်ပုံကျမ်း"),
                Font = _fontBrandTitle,
                ForeColor = Color.FromArgb(18, 48, 102),
                AutoSize = false,
                AutoEllipsis = true,
                UseMnemonic = false,
                Dock = DockStyle.Top,
                Width = 360,
                Height = MeasureSingleLineLabelHeight(_fontBrandTitle, 6),
                TextAlign = ContentAlignment.MiddleLeft,
                Margin = new Padding(0),
                Padding = new Padding(2, 0, 2, 0),
                Visible = false // Office CustomTaskPane frame already renders the title right above
            };

            var savedPanePrefs = ReviewWindowPreferencesStore.Load("word");
            _isSlimHeader = savedPanePrefs.HasSlimHeaderPreference
                ? savedPanePrefs.SlimTaskPaneHeader
                : (Screen.PrimaryScreen != null && Screen.PrimaryScreen.WorkingArea.Height < 860);

            _lblLexiconStats = new Label
            {
                Text = UiLocalizer.Pick("Official Thatpon + Dictionary • Htet Yar Zar (KU)", "သတ်ပုံကျမ်း + အဘိဓာန် • ထက်ရာဇာ (KU)"),
                Font = _fontBrandStats,
                ForeColor = Color.FromArgb(88, 100, 118),
                AutoSize = false,
                AutoEllipsis = true,
                UseMnemonic = false,
                Dock = DockStyle.Top,
                Width = 360,
                Height = MeasureSingleLineLabelHeight(_fontBrandStats, 5),
                TextAlign = ContentAlignment.MiddleLeft,
                Margin = new Padding(0, 0, 0, 3),
                Padding = new Padding(2, 0, 2, 0),
                Visible = !_isSlimHeader
            };

            // Deterministic 1-row 4-column grid (Lang | Eco | About | Slim)
            var brandPillsGrid = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 4,
                RowCount = 1,
                Margin = new Padding(0),
                Padding = new Padding(0)
            };
            brandPillsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 24F));
            brandPillsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34F));
            brandPillsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 22F));
            brandPillsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20F));
            brandPillsGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            int initBrandPillH = MeasureSingleLineButtonHeight(_fontSmallBold, 10);
            _btnLangToggle = CreateToolbarSlotButton(
                UiLocalizer.FormatLanguageBadge(),
                Color.FromArgb(236, 245, 255),
                Color.FromArgb(18, 68, 152),
                Color.FromArgb(188, 210, 244),
                _fontSmallBold,
                initBrandPillH);
            _btnLangToggle.Margin = new Padding(0, 1, 2, 1);
            _btnLangToggle.Click += (s, e) => RequestToggleLanguage?.Invoke();

            _ecoModeMenu = new ContextMenuStrip { Font = _fontBody };
            _btnEcoMode = CreateToolbarSlotButton(
                EcoPerformanceGovernor.FormatBadgeLabel(EcoModePreference.Auto, false),
                Color.FromArgb(238, 244, 254),
                Color.FromArgb(24, 78, 162),
                Color.FromArgb(196, 214, 245),
                _fontSmallBold,
                initBrandPillH);
            _btnEcoMode.Margin = new Padding(1, 1, 2, 1);
            _btnEcoMode.Click += (s, e) => ShowEcoModeDropdownMenu();

            _btnAboutLic = CreateToolbarSlotButton(
                UiLocalizer.Pick("ⓘ About", "ⓘ အချက်"),
                Color.FromArgb(240, 245, 255),
                Color.FromArgb(22, 74, 158),
                Color.FromArgb(196, 214, 245),
                _fontSmallBold,
                initBrandPillH);
            _btnAboutLic.Margin = new Padding(1, 1, 2, 1);
            _btnAboutLic.Click += (s, e) => RequestLicenseDialog?.Invoke();

            _btnSlimHeader = CreateToolbarSlotButton(
                _isSlimHeader ? UiLocalizer.Pick("▾ Full", "▾ အပြည့်") : UiLocalizer.Pick("▴ Slim", "▴ ကျစ်လျစ်"),
                _isSlimHeader ? Color.FromArgb(224, 240, 255) : Color.FromArgb(244, 247, 252),
                Color.FromArgb(20, 68, 148),
                Color.FromArgb(186, 208, 242),
                _fontSmallBold,
                initBrandPillH);
            _btnSlimHeader.Margin = new Padding(1, 1, 0, 1);
            _btnSlimHeader.Click += (s, e) => ToggleSlimTaskPaneChrome();

            brandPillsGrid.Controls.Add(_btnLangToggle, 0, 0);
            brandPillsGrid.Controls.Add(_btnEcoMode, 1, 0);
            brandPillsGrid.Controls.Add(_btnAboutLic, 2, 0);
            brandPillsGrid.Controls.Add(_btnSlimHeader, 3, 0);

            brandRow.Controls.Add(_lblBrandTitle, 0, 0);
            brandRow.Controls.Add(_lblLexiconStats, 0, 1);
            brandRow.Controls.Add(brandPillsGrid, 0, 2);

            // Row 1: 4-Tab Segmented Workspace Switcher (Proofing | Dictionary | Toolkit | Custom Words)
            var tabStrip = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 4,
                RowCount = 1,
                BackColor = Color.FromArgb(236, 240, 247),
                Padding = new Padding(3),
                Margin = new Padding(0, 0, 0, 6)
            };
            tabStrip.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 28F));
            tabStrip.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 24F));
            tabStrip.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 24F));
            tabStrip.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 24F));
            tabStrip.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            int initTabBtnH = MeasureSingleLineButtonHeight(_fontTabActive, 12);
            _btnTabProofing = CreateToolbarSlotButton("စစ်ဆေး (0)", Color.FromArgb(22, 76, 162), Color.White, Color.FromArgb(22, 76, 162), _fontTabActive, initTabBtnH);
            _btnTabProofing.Click += (s, e) => SwitchWorkspaceTab(TaskPaneWorkspaceTab.Proofing);

            _btnTabDictionary = CreateToolbarSlotButton("အဘိဓာန်", Color.FromArgb(236, 240, 247), Color.FromArgb(55, 65, 82), Color.FromArgb(236, 240, 247), _fontTabNormal, initTabBtnH);
            _btnTabDictionary.Click += (s, e) => SwitchWorkspaceTab(TaskPaneWorkspaceTab.Dictionary);

            _btnTabToolkit = CreateToolbarSlotButton("ကိရိယာ", Color.FromArgb(236, 240, 247), Color.FromArgb(55, 65, 82), Color.FromArgb(236, 240, 247), _fontTabNormal, initTabBtnH);
            _btnTabToolkit.Click += (s, e) => SwitchWorkspaceTab(TaskPaneWorkspaceTab.Toolkit);

            _btnTabCustom = CreateToolbarSlotButton("မှတ်သား", Color.FromArgb(236, 240, 247), Color.FromArgb(55, 65, 82), Color.FromArgb(236, 240, 247), _fontTabNormal, initTabBtnH);
            _btnTabCustom.Click += (s, e) => SwitchWorkspaceTab(TaskPaneWorkspaceTab.CustomWords);

            tabStrip.Controls.Add(_btnTabProofing, 0, 0);
            tabStrip.Controls.Add(_btnTabDictionary, 1, 0);
            tabStrip.Controls.Add(_btnTabToolkit, 2, 0);
            tabStrip.Controls.Add(_btnTabCustom, 3, 0);

            // Row 2: Toast Notification Banner (Hidden unless triggered)
            _pnlToast = new Panel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = Color.FromArgb(228, 246, 234),
                Padding = new Padding(8, 5, 8, 5),
                Margin = new Padding(0, 0, 0, 6),
                Visible = false
            };
            _lblToast = new Label
            {
                Text = string.Empty,
                Font = _fontSmallBold,
                ForeColor = Color.FromArgb(18, 112, 50),
                AutoSize = true,
                UseMnemonic = false,
                Dock = DockStyle.Fill,
                Tag = WrapTag
            };
            _pnlToast.Controls.Add(_lblToast);

            // ================= SUB-TOOLBAR A: PROOFING WORKSPACE =================
            _proofingToolbar = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1,
                RowCount = 7,
                Margin = new Padding(0),
                Padding = new Padding(0)
            };
            _proofingToolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            for (int r = 0; r < 7; r++)
            {
                _proofingToolbar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            }

            // Style Mode Selector (Casual | Standard | Official)
            _styleGrid = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 3,
                RowCount = 1,
                Margin = new Padding(0, 0, 0, 2)
            };
            _styleGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33F));
            _styleGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.34F));
            _styleGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33F));
            _styleGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            int initStyleBtnH = MeasureSingleLineButtonHeight(_fontSmallBold, 11);
            _btnStyleCasual = CreateToolbarSlotButton("အရပ်သုံး", Color.FromArgb(240, 243, 249), Color.FromArgb(50, 60, 76), Color.FromArgb(214, 220, 232), _fontSmall, initStyleBtnH);
            _btnStyleCasual.Click += (s, e) => ChangeStyleMode(ProofingStyleMode.ColloquialPermissive);
            _toolTip.SetToolTip(_btnStyleCasual, "အရပ်သုံး စကားပြော/လူမှုကွန်ရက်စနစ် (တခု၊ ကျနော်၊ ဒါပေမယ့်၊ စျေး စသည်တို့ကို ခွင့်ပြုသည်)");

            _btnStyleGeneral = CreateToolbarSlotButton("စံသတ်ပုံ", Color.FromArgb(24, 90, 188), Color.White, Color.FromArgb(24, 90, 188), _fontSmallBold, initStyleBtnH);
            _btnStyleGeneral.Click += (s, e) => ChangeStyleMode(ProofingStyleMode.GeneralStandard);
            _toolTip.SetToolTip(_btnStyleGeneral, "အများသုံး/လုပ်ငန်းသုံး စံသတ်ပုံစနစ် (ပါတယ်၊ တွေ စသည့် အပြောစကားများကို ခွင့်ပြုသည်)");

            _btnStyleFormal = CreateToolbarSlotButton("ရုံးသုံး", Color.FromArgb(240, 243, 249), Color.FromArgb(50, 60, 76), Color.FromArgb(214, 220, 232), _fontSmall, initStyleBtnH);
            _btnStyleFormal.Click += (s, e) => ChangeStyleMode(ProofingStyleMode.FormalOfficial);
            _toolTip.SetToolTip(_btnStyleFormal, "အစိုးရရုံးသုံးနှင့် စာပေအရေးအသားစနစ် (ပါတယ် ➔ ပါသည်၊ တွေ ➔ များ ပါ စစ်ဆေးသည်)");

            _styleGrid.Controls.Add(_btnStyleCasual, 0, 0);
            _styleGrid.Controls.Add(_btnStyleGeneral, 1, 0);
            _styleGrid.Controls.Add(_btnStyleFormal, 2, 0);

            _lblStyleHint = new Label
            {
                Text = "စံသတ်ပုံစနစ် — နေ့စဉ်နှင့် လုပ်ငန်းသုံး စာလုံးပေါင်းများကို စစ်ဆေးသည်",
                Font = _fontBrandStats,
                ForeColor = Color.FromArgb(95, 106, 124),
                AutoSize = false,
                AutoEllipsis = true,
                UseMnemonic = false,
                Dock = DockStyle.Top,
                Width = 360,
                Height = MeasureSingleLineLabelHeight(_fontBrandStats, 5),
                TextAlign = ContentAlignment.MiddleLeft,
                Margin = new Padding(0, 0, 0, 4),
                Padding = new Padding(2, 0, 2, 0),
                Visible = !_isSlimHeader
            };

            // Primary Action Strip (Scan Doc | Scan Sel | Review & Fix | Clear)
            _actionStrip = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 4,
                RowCount = 1,
                Margin = new Padding(0, 0, 0, 5)
            };
            _actionStrip.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 27F));
            _actionStrip.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 23F));
            _actionStrip.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 31F));
            _actionStrip.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 19F));
            _actionStrip.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            int initActionBtnH = MeasureSingleLineButtonHeight(_fontSmallBold, 13);
            _btnScanAll = CreateToolbarSlotButton("စာတမ်းစစ်", Color.FromArgb(24, 90, 188), Color.White, Color.FromArgb(20, 76, 162), _fontSmallBold, initActionBtnH);
            _btnScanAll.Click += (s, e) =>
            {
                SetScanningState(true);
                RequestFullDocumentScan?.Invoke();
            };
            _toolTip.SetToolTip(_btnScanAll, "စာကိုယ်၊ ဇယားကွက်နှင့် ခေါင်းစီး/အောက်ခြေ အားလုံးကို စစ်ဆေးရန်");

            _btnScanSelection = CreateToolbarSlotButton("ရွေးစစ်", Color.FromArgb(234, 243, 255), Color.FromArgb(20, 74, 158), Color.FromArgb(182, 208, 244), _fontSmallBold, initActionBtnH);
            _btnScanSelection.Click += (s, e) =>
            {
                SetScanningState(true);
                RequestSelectionScan?.Invoke();
            };
            _toolTip.SetToolTip(_btnScanSelection, "Highlight ရွေးထားသော စာသား/ဇယားကွက် (သို့မဟုတ် လက်ရှိစာပိုဒ်) ကိုသာ အမြန်စစ်ဆေးရန်");

            _btnFixAll = CreateToolbarSlotButton("စိစစ်ပြင်", Color.FromArgb(22, 132, 68), Color.White, Color.FromArgb(18, 114, 58), _fontSmallBold, initActionBtnH);
            _btnFixAll.Click += (s, e) => RequestFixAllIssues?.Invoke(_currentFilter);
            _toolTip.SetToolTip(_btnFixAll, "ရွေးချယ်ထားသော စစ်ထုတ်မှုအလိုက် အမှားများကို စာတမ်းမပိတ်ဆို့ဘဲ တိုက်ရိုက်စိစစ်ပြင်ဆင်ရန်");

            _btnClearLines = CreateToolbarSlotButton(
                UiLocalizer.Pick("Clear", "ရှင်း"),
                Color.FromArgb(242, 244, 248), Color.FromArgb(55, 65, 80), Color.FromArgb(215, 220, 230), _fontSmall, initActionBtnH);
            _btnClearLines.Click += (s, e) => RequestClearUnderlines?.Invoke();

            _actionStrip.Controls.Add(_btnScanAll, 0, 0);
            _actionStrip.Controls.Add(_btnScanSelection, 1, 0);
            _actionStrip.Controls.Add(_btnFixAll, 2, 0);
            _actionStrip.Controls.Add(_btnClearLines, 3, 0);

            // Filter Pills + Issue Stepper (All | Spelling | Grammar | Context | ↑ | ↓)
            var filterAndStepRow = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 6,
                RowCount = 1,
                Margin = new Padding(0, 0, 0, 4)
            };
            filterAndStepRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 21F));
            filterAndStepRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 21F));
            filterAndStepRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20F));
            filterAndStepRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20F));
            filterAndStepRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 9F));
            filterAndStepRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 9F));
            filterAndStepRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            int initFilterBtnH = MeasureSingleLineButtonHeight(_fontSmall, 10);
            _btnFilterAll = CreateToolbarSlotButton("အားလုံး (0)", Color.FromArgb(30, 65, 130), Color.White, Color.FromArgb(30, 65, 130), _fontSmall, initFilterBtnH);
            _btnFilterAll.Click += (s, e) => SetFilterMode(IssueFilterMode.All);

            _btnFilterSpelling = CreateToolbarSlotButton("သတ်ပုံ (0)", Color.FromArgb(253, 237, 236), Color.FromArgb(168, 28, 28), Color.FromArgb(242, 202, 200), _fontSmall, initFilterBtnH);
            _btnFilterSpelling.Click += (s, e) => SetFilterMode(IssueFilterMode.SpellingOnly);

            _btnFilterGrammar = CreateToolbarSlotButton("သဒ္ဒါ (0)", Color.FromArgb(234, 243, 255), Color.FromArgb(22, 78, 168), Color.FromArgb(196, 218, 248), _fontSmall, initFilterBtnH);
            _btnFilterGrammar.Click += (s, e) => SetFilterMode(IssueFilterMode.GrammarOnly);

            _btnFilterContext = CreateToolbarSlotButton("အနက် (0)", Color.FromArgb(255, 246, 226), Color.FromArgb(168, 98, 6), Color.FromArgb(245, 214, 152), _fontSmall, initFilterBtnH);
            _btnFilterContext.Click += (s, e) => SetFilterMode(IssueFilterMode.ContextOnly);
            _toolTip.SetToolTip(_btnFilterContext, "အနက်သံသယ စိစစ်ရန် (ဝါကျအနက်နှင့် တိုက်ဆိုင်စစ်ဆေးရမည့် စကားစပ်သတိပြုချက်များ)");

            _btnPrevIssue = CreateToolbarSlotButton("↑", Color.FromArgb(242, 244, 248), Color.FromArgb(45, 55, 72), Color.FromArgb(215, 220, 230), _fontSmallBold, initFilterBtnH);
            _btnPrevIssue.Click += (s, e) => StepThroughIssues(-1);
            _toolTip.SetToolTip(_btnPrevIssue, "ရှေ့အမှားသို့ သွားရန်");

            _btnNextIssue = CreateToolbarSlotButton("↓", Color.FromArgb(242, 244, 248), Color.FromArgb(45, 55, 72), Color.FromArgb(215, 220, 230), _fontSmallBold, initFilterBtnH);
            _btnNextIssue.Click += (s, e) => StepThroughIssues(+1);
            _toolTip.SetToolTip(_btnNextIssue, "နောက်အမှားသို့ သွားရန်");

            filterAndStepRow.Controls.Add(_btnFilterAll, 0, 0);
            filterAndStepRow.Controls.Add(_btnFilterSpelling, 1, 0);
            filterAndStepRow.Controls.Add(_btnFilterGrammar, 2, 0);
            filterAndStepRow.Controls.Add(_btnFilterContext, 3, 0);
            filterAndStepRow.Controls.Add(_btnPrevIssue, 4, 0);
            filterAndStepRow.Controls.Add(_btnNextIssue, 5, 0);

            _pnlScanProgress = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                RowCount = 1,
                BackColor = Color.FromArgb(232, 242, 255),
                Padding = new Padding(7, 4, 6, 4),
                Margin = new Padding(0, 0, 0, 4),
                Visible = false
            };
            _pnlScanProgress.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 74F));
            _pnlScanProgress.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 26F));
            _pnlScanProgress.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            int initScanBannerH = MeasureSingleLineButtonHeight(_fontSmallBold, 8);
            _lblScanProgress = new Label
            {
                Text = "⟳ စစ်ဆေးနေသည်...",
                Font = _fontSmallBold,
                ForeColor = Color.FromArgb(20, 74, 162),
                AutoSize = false,
                AutoEllipsis = true,
                UseMnemonic = false,
                Width = 260,
                Height = initScanBannerH,
                MinimumSize = new Size(0, initScanBannerH),
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                Margin = new Padding(0, 1, 6, 1)
            };

            _btnStopScan = CreateToolbarSlotButton(
                "■ ရပ်မည်",
                Color.FromArgb(254, 235, 235),
                Color.FromArgb(178, 28, 28),
                Color.FromArgb(238, 182, 182),
                _fontSmallBold,
                initScanBannerH);
            _btnStopScan.Margin = new Padding(0);
            _btnStopScan.Click += (s, e) => RequestCancelScan?.Invoke();
            _toolTip.SetToolTip(_btnStopScan, "လက်ရှိ စစ်ဆေးနေမှုကို ချက်ချင်းရပ်တန့်ရန် (စက်မလေးစေရန်)");

            _pnlScanProgress.Controls.Add(_lblScanProgress, 0, 0);
            _pnlScanProgress.Controls.Add(_btnStopScan, 1, 0);

            _lblSummary = new Label
            {
                Text = "အသင့်ရှိနေပါသည် — စာရိုက်သည်နှင့် အလိုအလျောက် စစ်ဆေးပေးပါမည်",
                Font = _fontSmallBold,
                ForeColor = Color.FromArgb(22, 120, 58),
                AutoSize = false,
                AutoEllipsis = true,
                UseMnemonic = false,
                Dock = DockStyle.Fill,
                Width = 260,
                Height = MeasureSingleLineLabelHeight(_fontSmallBold, 6),
                TextAlign = ContentAlignment.MiddleLeft,
                Margin = new Padding(0),
                Padding = new Padding(2, 0, 2, 0)
            };

            _proofingReportMenu = new ContextMenuStrip { Font = _fontBody };
            _btnExportReport = CreateToolbarSlotButton(
                UiLocalizer.Pick("≡ Report ▾", "≡ အစီရင်ခံစာ ▾"),
                Color.FromArgb(236, 245, 255),
                Color.FromArgb(18, 68, 152),
                Color.FromArgb(182, 208, 244),
                _fontSmallBold,
                initFilterBtnH);
            _btnExportReport.Margin = new Padding(4, 0, 0, 0);
            _btnExportReport.Click += (s, e) =>
            {
                _proofingReportMenu.Items.Clear();
                var miDocx = new ToolStripMenuItem(UiLocalizer.Pick(
                    "▤ Printable A4 Word Report (.docx — Recommended)",
                    "▤ ပုံနှိပ်ရန်အသင့် A4 Word အစီရင်ခံစာ (.docx — အကြံပြု)")) { Font = _fontSmallBold };
                miDocx.Click += (_, __) => RequestExportProofingReport?.Invoke(ProofingReportExportFormat.PrintableA4WordDocument);
                _proofingReportMenu.Items.Add(miDocx);

                _proofingReportMenu.Items.Add(
                    UiLocalizer.Pick("▤ Multi-Sheet Excel Report (.xlsx)", "▤ Multi-Sheet Excel အစီရင်ခံစာ (.xlsx)"),
                    null,
                    (_, __) => RequestExportProofingReport?.Invoke(ProofingReportExportFormat.FriendlyExcelWorkbook));

                _proofingReportMenu.Items.Add(
                    UiLocalizer.Pick("▤ UTF-8 CSV Spreadsheet (.csv)", "▤ UTF-8 CSV ဇယားဖိုင် (.csv)"),
                    null,
                    (_, __) => RequestExportProofingReport?.Invoke(ProofingReportExportFormat.FriendlyCsvSpreadsheet));

                _proofingReportMenu.Items.Add(
                    UiLocalizer.Pick("▤ PowerPoint Executive Summary (.pptx)", "▤ PowerPoint အမှုဆောင် ဆလိုက်တွဲ (.pptx)"),
                    null,
                    (_, __) => RequestExportProofingReport?.Invoke(ProofingReportExportFormat.ExecutivePowerPointDeck));

                _proofingReportMenu.Items.Add(new ToolStripSeparator());

                _proofingReportMenu.Items.Add(
                    UiLocalizer.Pick("◈ Interactive HTML / Save as PDF", "◈ HTML / PDF ပုံနှိပ်အစီရင်ခံစာ"),
                    null,
                    (_, __) => RequestExportProofingReport?.Invoke(ProofingReportExportFormat.InteractiveHtmlAndPdf));

                _proofingReportMenu.Items.Add(new ToolStripSeparator());

                _proofingReportMenu.Items.Add(
                    UiLocalizer.Pick("⎘ Copy Summary to Clipboard", "⎘ အနှစ်ချုပ် Clipboard ကူးယူမည်"),
                    null,
                    (_, __) => RequestExportProofingReport?.Invoke(ProofingReportExportFormat.CopySummaryToClipboard));
                _proofingReportMenu.Show(_btnExportReport, new Point(0, _btnExportReport.Height));
            };

            _summaryAndReportRow = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                RowCount = 1,
                Margin = new Padding(0)
            };
            _summaryAndReportRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 76F));
            _summaryAndReportRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 24F));
            _summaryAndReportRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _summaryAndReportRow.Controls.Add(_lblSummary, 0, 0);
            _summaryAndReportRow.Controls.Add(_btnExportReport, 1, 0);

            // Sticky Pinned Docked Review Studio Header (never scrolls away while reviewing 30+ items!)
            _pnlStickyDockedBar = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1,
                RowCount = 3,
                BackColor = Color.FromArgb(240, 246, 255),
                Padding = new Padding(7, 5, 7, 6),
                Margin = new Padding(0, 2, 0, 0),
                Visible = false
            };
            _pnlStickyDockedBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _pnlStickyDockedBar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _pnlStickyDockedBar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _pnlStickyDockedBar.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var dockTopRow = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 3,
                RowCount = 1,
                Margin = new Padding(0, 0, 0, 3)
            };
            dockTopRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 54F));
            dockTopRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25F));
            dockTopRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 21F));
            dockTopRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            _lblDockedTitle = new Label
            {
                Text = "⇥ Docked Review",
                Font = _fontSmallBold,
                ForeColor = Color.FromArgb(16, 52, 112),
                AutoSize = false,
                AutoEllipsis = true,
                UseMnemonic = false,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                Height = initFilterBtnH,
                Margin = new Padding(0)
            };

            var btnDockPopOut = CreateToolbarSlotButton(
                UiLocalizer.Pick("⧉ Window", "⧉ အကျယ်"),
                Color.White, Color.FromArgb(18, 72, 152), Color.FromArgb(172, 202, 242), _fontSmallBold, initFilterBtnH);
            btnDockPopOut.Margin = new Padding(2, 0, 2, 0);
            btnDockPopOut.Click += (s, e) => PopOutFromStickyDockedBar();

            var btnDockExit = CreateToolbarSlotButton(
                UiLocalizer.Pick("✕ Exit", "✕ ပိတ်"),
                Color.White, Color.FromArgb(72, 84, 98), Color.FromArgb(204, 214, 226), _fontSmall, initFilterBtnH);
            btnDockExit.Margin = new Padding(2, 0, 0, 0);
            btnDockExit.Click += (s, e) => ExitDockedChecklistMode();

            dockTopRow.Controls.Add(_lblDockedTitle, 0, 0);
            dockTopRow.Controls.Add(btnDockPopOut, 1, 0);
            dockTopRow.Controls.Add(btnDockExit, 2, 0);

            var dockPillStrip = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 5,
                RowCount = 1,
                Margin = new Padding(0, 0, 0, 4)
            };
            dockPillStrip.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 21F));
            dockPillStrip.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 18F));
            dockPillStrip.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 19F));
            dockPillStrip.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 19F));
            dockPillStrip.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 23F));
            dockPillStrip.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var btnDockSure = CreateToolbarSlotButton(
                UiLocalizer.Pick("☑ Sure", "☑ သေချာ"),
                Color.FromArgb(224, 245, 233), Color.FromArgb(16, 102, 54), Color.FromArgb(148, 208, 172), _fontSmallBold, initFilterBtnH);
            btnDockSure.Click += (s, e) => SetAllDockedCheckStates(sureOnly: true, checkAll: false);

            var btnDockAll = CreateToolbarSlotButton(
                UiLocalizer.Pick("☑ All", "☑ အားလုံး"),
                Color.White, Color.FromArgb(28, 56, 92), Color.FromArgb(196, 210, 228), _fontSmall, initFilterBtnH);
            btnDockAll.Click += (s, e) => SetAllDockedCheckStates(sureOnly: false, checkAll: true);

            var btnDockNone = CreateToolbarSlotButton(
                UiLocalizer.Pick("☐ None", "☐ ဖြုတ်"),
                Color.White, Color.FromArgb(88, 98, 112), Color.FromArgb(204, 214, 226), _fontSmall, initFilterBtnH);
            btnDockNone.Click += (s, e) => SetAllDockedCheckStates(sureOnly: false, checkAll: false);

            var btnDockUndo = CreateToolbarSlotButton(
                UiLocalizer.Pick("↶ Undo", "↶ နောက်"),
                Color.White, Color.FromArgb(36, 58, 88), Color.FromArgb(196, 210, 228), _fontSmall, initFilterBtnH);
            btnDockUndo.Click += (s, e) => RequestUndoLastAction?.Invoke();

            var btnDockReport = CreateToolbarSlotButton(
                UiLocalizer.Pick("≡ Report ▾", "≡ အစီရင် ▾"),
                Color.White, Color.FromArgb(18, 68, 152), Color.FromArgb(182, 208, 244), _fontSmallBold, initFilterBtnH);
            btnDockReport.Click += (s, e) => _btnExportReport.PerformClick();

            dockPillStrip.Controls.Add(btnDockSure, 0, 0);
            dockPillStrip.Controls.Add(btnDockAll, 1, 0);
            dockPillStrip.Controls.Add(btnDockNone, 2, 0);
            dockPillStrip.Controls.Add(btnDockUndo, 3, 0);
            dockPillStrip.Controls.Add(btnDockReport, 4, 0);

            _btnDockedApply = CreateToolbarSlotButton(
                UiLocalizer.Pick("✓ Apply Selected Fixes", "✓ ရွေးထားသည်များကို ပြင်မည်"),
                Color.FromArgb(22, 132, 68), Color.White, Color.FromArgb(18, 110, 56), _fontSmallBold, initActionBtnH);
            _btnDockedApply.Margin = new Padding(0);
            _btnDockedApply.Click += (s, e) => ApplyDockedBatchFromStickyBar();

            _pnlStickyDockedBar.Controls.Add(dockTopRow, 0, 0);
            _pnlStickyDockedBar.Controls.Add(dockPillStrip, 0, 1);
            _pnlStickyDockedBar.Controls.Add(_btnDockedApply, 0, 2);

            _proofingToolbar.Controls.Add(_styleGrid, 0, 0);
            _proofingToolbar.Controls.Add(_lblStyleHint, 0, 1);
            _proofingToolbar.Controls.Add(_actionStrip, 0, 2);
            _proofingToolbar.Controls.Add(filterAndStepRow, 0, 3);
            _proofingToolbar.Controls.Add(_pnlScanProgress, 0, 4);
            _proofingToolbar.Controls.Add(_summaryAndReportRow, 0, 5);
            _proofingToolbar.Controls.Add(_pnlStickyDockedBar, 0, 6);

            // ================= SUB-TOOLBAR B: DICTIONARY & PROVERBS EXPLORER =================
            _dictionaryToolbar = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1,
                RowCount = 4,
                Margin = new Padding(0),
                Padding = new Padding(0),
                Visible = false
            };
            _dictionaryToolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _dictionaryToolbar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _dictionaryToolbar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _dictionaryToolbar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _dictionaryToolbar.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var searchInputGrid = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 3,
                RowCount = 1,
                Margin = new Padding(0, 0, 0, 5)
            };
            searchInputGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58F));
            searchInputGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 24F));
            searchInputGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 18F));
            searchInputGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            _txtDictionarySearch = new TextBox
            {
                Dock = DockStyle.Fill,
                Font = _fontInput,
                Margin = new Padding(2, 3, 4, 3)
            };
            _txtDictionarySearch.HandleCreated += (s, e) => UpdateCueBanners();
            _txtDictionarySearch.TextChanged += (s, e) =>
            {
                if (_suppressSearchTextChanged)
                    return;
                _searchDebounceTimer.Stop();
                _searchDebounceTimer.Start();
            };
            _txtDictionarySearch.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    _searchDebounceTimer.Stop();
                    ExecuteDictionarySearchNow();
                }
            };

            int initAuxBtnH = MeasureSingleLineButtonHeight(_fontSmall, 11);
            _btnLookupSelection = CreateToolbarSlotButton(
                UiLocalizer.Pick("Selection", "စာတမ်းမှယူ"),
                Color.FromArgb(234, 243, 255), Color.FromArgb(20, 74, 158), Color.FromArgb(190, 212, 246), _fontSmall, initAuxBtnH);
            _btnLookupSelection.Click += (s, e) =>
            {
                string selText = (RequestGetSelectedDocumentText?.Invoke() ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(selText))
                {
                    ShowToastBanner(
                        UiLocalizer.Pick(
                            "Please highlight a word in the document first.",
                            "စာတမ်းထဲ၌ ရှာဖွေလိုသော ဝေါဟာရကို အရင် ရွေးချယ် (Highlight) ပေးပါ။"),
                        isSuccess: false);
                    return;
                }
                OpenDictionaryWithQuery(selText);
            };

            _btnClearSearch = CreateToolbarSlotButton(
                UiLocalizer.Pick("Clear", "ရှင်းမည်"),
                Color.FromArgb(242, 244, 248), Color.FromArgb(50, 60, 76), Color.FromArgb(215, 220, 230), _fontSmall, initAuxBtnH);
            _btnClearSearch.Click += (s, e) =>
            {
                _showingSavedBookmarksView = false;
                SetDictionarySearchTextSilently(string.Empty);
                ExecuteDictionarySearchNow();
                _txtDictionarySearch.Focus();
            };

            searchInputGrid.Controls.Add(_txtDictionarySearch, 0, 0);
            searchInputGrid.Controls.Add(_btnLookupSelection, 1, 0);
            searchInputGrid.Controls.Add(_btnClearSearch, 2, 0);

            // History Navigation & Shared Bookmarks Bar (← Back | Next → | ★ Saved (N))
            var dictNavGrid = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 3,
                RowCount = 1,
                Margin = new Padding(0, 0, 0, 4),
                Padding = new Padding(0)
            };
            dictNavGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 27F));
            dictNavGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 27F));
            dictNavGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46F));
            dictNavGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            _btnDictBack = CreateToolbarSlotButton(
                UiLocalizer.Pick("← Back", "← ရှေ့"),
                Color.FromArgb(242, 244, 248), Color.FromArgb(50, 60, 76), Color.FromArgb(215, 220, 230), _fontSmall, initFilterBtnH);
            _btnDictBack.Enabled = false;
            _btnDictBack.Click += (s, e) => NavigateDictionaryHistory(-1);

            _btnDictForward = CreateToolbarSlotButton(
                UiLocalizer.Pick("Next →", "နောက် →"),
                Color.FromArgb(242, 244, 248), Color.FromArgb(50, 60, 76), Color.FromArgb(215, 220, 230), _fontSmall, initFilterBtnH);
            _btnDictForward.Enabled = false;
            _btnDictForward.Click += (s, e) => NavigateDictionaryHistory(+1);

            _btnDictSaved = CreateToolbarSlotButton(
                UiLocalizer.Pick("★ Saved (0)", "★ မှတ်သား (0)"),
                Color.FromArgb(255, 248, 230), Color.FromArgb(148, 86, 8), Color.FromArgb(242, 214, 152), _fontSmallBold, initFilterBtnH);
            _btnDictSaved.Click += (s, e) => ToggleSavedBookmarksView();

            dictNavGrid.Controls.Add(_btnDictBack, 0, 0);
            dictNavGrid.Controls.Add(_btnDictForward, 1, 0);
            dictNavGrid.Controls.Add(_btnDictSaved, 2, 0);

            // Deterministic 2-row Dictionary Category Grid (eliminates FlowLayoutPanel-in-TableLayoutPanel phantom height!)
            var dictCatGrid = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1,
                RowCount = 2,
                Margin = new Padding(0, 0, 0, 4),
                Padding = new Padding(0)
            };
            dictCatGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            dictCatGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            dictCatGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var dictCatRowTop = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 4,
                RowCount = 1,
                Margin = new Padding(0, 0, 0, 2),
                Padding = new Padding(0)
            };
            dictCatRowTop.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 19F));
            dictCatRowTop.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25F));
            dictCatRowTop.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 27F));
            dictCatRowTop.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 29F));
            dictCatRowTop.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var dictCatRowBottom = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 3,
                RowCount = 1,
                Margin = new Padding(0),
                Padding = new Padding(0)
            };
            dictCatRowBottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 32F));
            dictCatRowBottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36F));
            dictCatRowBottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 32F));
            dictCatRowBottom.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            _btnDictCatAll = CreateToolbarSlotButton("အားလုံး", Color.FromArgb(24, 90, 188), Color.White, Color.FromArgb(24, 90, 188), _fontSmall, initFilterBtnH);
            _btnDictCatAll.Click += (s, e) => SetDictionaryCategory(DictionaryCategoryFilter.All);

            _btnDictCatThatpon = CreateToolbarSlotButton("သတ်ပုံကျမ်း", Color.FromArgb(240, 243, 249), Color.FromArgb(45, 55, 72), Color.FromArgb(214, 220, 232), _fontSmall, initFilterBtnH);
            _btnDictCatThatpon.Click += (s, e) => SetDictionaryCategory(DictionaryCategoryFilter.OfficialThatpon);

            _btnDictCatAbidan = CreateToolbarSlotButton("အဘိဓာန်", Color.FromArgb(240, 243, 249), Color.FromArgb(45, 55, 72), Color.FromArgb(214, 220, 232), _fontSmall, initFilterBtnH);
            _btnDictCatAbidan.Click += (s, e) => SetDictionaryCategory(DictionaryCategoryFilter.AbidanMeaning);

            _btnDictCatEncyc = CreateToolbarSlotButton("စွယ်စုံဗဟုသုတ", Color.FromArgb(240, 243, 249), Color.FromArgb(45, 55, 72), Color.FromArgb(214, 220, 232), _fontSmall, initFilterBtnH);
            _btnDictCatEncyc.Click += (s, e) => SetDictionaryCategory(DictionaryCategoryFilter.EncyclopediaKnowledge);

            _btnDictCatDomain = CreateToolbarSlotButton("ပညာရပ်", Color.FromArgb(240, 243, 249), Color.FromArgb(45, 55, 72), Color.FromArgb(214, 220, 232), _fontSmall, initFilterBtnH);
            _btnDictCatDomain.Click += (s, e) => SetDictionaryCategory(DictionaryCategoryFilter.SpecializedDomains);

            _btnDictCatPropn = CreateToolbarSlotButton("နိုင်ငံ/မြို့", Color.FromArgb(240, 243, 249), Color.FromArgb(45, 55, 72), Color.FromArgb(214, 220, 232), _fontSmall, initFilterBtnH);
            _btnDictCatPropn.Click += (s, e) => SetDictionaryCategory(DictionaryCategoryFilter.ProperNounsAndPlaces);

            _btnDictCatProverb = CreateToolbarSlotButton("စကားပုံ", Color.FromArgb(240, 243, 249), Color.FromArgb(45, 55, 72), Color.FromArgb(214, 220, 232), _fontSmall, initFilterBtnH);
            _btnDictCatProverb.Click += (s, e) => SetDictionaryCategory(DictionaryCategoryFilter.ProverbsAndSayings);

            dictCatRowTop.Controls.Add(_btnDictCatAll, 0, 0);
            dictCatRowTop.Controls.Add(_btnDictCatThatpon, 1, 0);
            dictCatRowTop.Controls.Add(_btnDictCatAbidan, 2, 0);
            dictCatRowTop.Controls.Add(_btnDictCatEncyc, 3, 0);

            dictCatRowBottom.Controls.Add(_btnDictCatDomain, 0, 0);
            dictCatRowBottom.Controls.Add(_btnDictCatPropn, 1, 0);
            dictCatRowBottom.Controls.Add(_btnDictCatProverb, 2, 0);

            dictCatGrid.Controls.Add(dictCatRowTop, 0, 0);
            dictCatGrid.Controls.Add(dictCatRowBottom, 0, 1);

            int initSubSummaryH = MeasureSingleLineLabelHeight(_fontSmallBold, 5);
            _lblDictSummary = new Label
            {
                Text = "သတ်ပုံကျမ်း၊ ပညာရပ် (၅) ရပ်၊ နိုင်ငံ/မြို့နှင့် စကားပုံများ အသင့်ရှာဖွေနိုင်သည်",
                Font = _fontSmallBold,
                ForeColor = Color.FromArgb(24, 82, 172),
                AutoSize = false,
                AutoEllipsis = true,
                UseMnemonic = false,
                Dock = DockStyle.Top,
                Width = 360,
                Height = initSubSummaryH,
                TextAlign = ContentAlignment.MiddleLeft,
                Margin = new Padding(0),
                Padding = new Padding(2, 0, 2, 0)
            };

            _dictionaryToolbar.Controls.Add(searchInputGrid, 0, 0);
            _dictionaryToolbar.Controls.Add(dictNavGrid, 0, 1);
            _dictionaryToolbar.Controls.Add(dictCatGrid, 0, 2);
            _dictionaryToolbar.Controls.Add(_lblDictSummary, 0, 3);

            // ================= SUB-TOOLBAR B2: FLAGSHIP DOCUMENT TOOLKIT & OFFICIAL SUITE =================
            _toolkitToolbar = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1,
                RowCount = 1,
                Margin = new Padding(0),
                Padding = new Padding(0),
                Visible = false
            };
            _toolkitToolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _toolkitToolbar.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            _lblToolkitSummary = new Label
            {
                Text = "ဖောင့်ပြောင်း၊ ဂဏန်း/ကျပ်ငွေ၊ မြန်မာသက္ကရာဇ်၊ ရုံးစာ နှင့် အရည်အသွေး စစ်ဆေးချက်",
                Font = _fontSmallBold,
                ForeColor = Color.FromArgb(20, 62, 138),
                AutoSize = false,
                AutoEllipsis = true,
                UseMnemonic = false,
                Dock = DockStyle.Top,
                Width = 360,
                Height = initSubSummaryH,
                TextAlign = ContentAlignment.MiddleLeft,
                Margin = new Padding(0),
                Padding = new Padding(2, 0, 2, 0)
            };
            _toolkitToolbar.Controls.Add(_lblToolkitSummary, 0, 0);

            // ================= SUB-TOOLBAR C: CUSTOM DICTIONARY MANAGER =================
            _customToolbar = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1,
                RowCount = 2,
                Margin = new Padding(0),
                Padding = new Padding(0),
                Visible = false
            };
            _customToolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _customToolbar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _customToolbar.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var addCustomGrid = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                RowCount = 1,
                Margin = new Padding(0, 0, 0, 4)
            };
            addCustomGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 68F));
            addCustomGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 32F));
            addCustomGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            _txtNewCustomWord = new TextBox
            {
                Dock = DockStyle.Fill,
                Font = _fontInput,
                Margin = new Padding(2, 3, 5, 3)
            };
            _txtNewCustomWord.HandleCreated += (s, e) => UpdateCueBanners();
            _txtNewCustomWord.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    AddManualCustomWordFromInput();
                }
            };

            _btnAddCustomWord = CreateToolbarSlotButton(
                UiLocalizer.Pick("+ Add Word", "+ မှတ်သားမည်"),
                Color.FromArgb(24, 90, 188), Color.FromArgb(255, 255, 255), Color.FromArgb(20, 76, 162), _fontSmallBold, initAuxBtnH);
            _btnAddCustomWord.Click += (s, e) => AddManualCustomWordFromInput();

            addCustomGrid.Controls.Add(_txtNewCustomWord, 0, 0);
            addCustomGrid.Controls.Add(_btnAddCustomWord, 1, 0);

            _lblCustomSummary = new Label
            {
                Text = "ကိုယ်ပိုင် / ရုံးသုံး မှတ်သားဝေါဟာရများ စာရင်း",
                Font = _fontSmallBold,
                ForeColor = Color.FromArgb(35, 65, 118),
                AutoSize = false,
                AutoEllipsis = true,
                UseMnemonic = false,
                Dock = DockStyle.Top,
                Width = 360,
                Height = initSubSummaryH,
                TextAlign = ContentAlignment.MiddleLeft,
                Margin = new Padding(0),
                Padding = new Padding(2, 0, 2, 0)
            };

            _customToolbar.Controls.Add(addCustomGrid, 0, 0);
            _customToolbar.Controls.Add(_lblCustomSummary, 0, 1);

            headerShell.Controls.Add(brandRow, 0, 0);
            headerShell.Controls.Add(tabStrip, 0, 1);
            headerShell.Controls.Add(_pnlToast, 0, 2);
            headerShell.Controls.Add(_proofingToolbar, 0, 3);
            headerShell.Controls.Add(_dictionaryToolbar, 0, 4);
            headerShell.Controls.Add(_toolkitToolbar, 0, 5);
            headerShell.Controls.Add(_customToolbar, 0, 6);

            // ================= DOUBLE-BUFFERED SCROLLABLE CARDS CANVAS =================
            _cardsPanel = new BufferedFlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoScroll = true,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                Padding = new Padding(10, 8, 10, 12),
                BackColor = Color.FromArgb(243, 245, 249)
            };
            _cardsPanel.ControlAdded += (s, e) =>
            {
                if (e.Control != null)
                {
                    UiFontCache.DisableMnemonicsRecursive(e.Control);
                }
            };
            _cardsPanel.SizeChanged += (s, e) => ResizeCardsToFitPanel();

            rootLayout.Controls.Add(headerShell, 0, 0);
            rootLayout.Controls.Add(_cardsPanel, 0, 1);

            Controls.Add(rootLayout);
            UiFontCache.DisableMnemonicsRecursive(this);
            ApplyDpiLayoutMetrics();
            ApplyStaticChromeLabelsAndTooltips();
            SetEcoModeState(EcoPerformanceGovernor.CurrentPreference, EcoPerformanceGovernor.Hardware.IsLowSpecHardware);
            UpdateWorkspaceTabStyles();
            UpdateStyleModeButtons();
            UpdateFilterButtonStyles();
            UpdateDictionaryCategoryStyles();
            UpdateDictionaryNavButtons();
            RefreshProofingCardsFull();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _searchDebounceTimer.Dispose();
                _toastTimer.Dispose();
                _toolTip.Dispose();
                _proofingReportMenu.Dispose();
                _ecoModeMenu.Dispose();

                _fontBrandTitle.Dispose();
                _fontBrandStats.Dispose();
                _fontTabActive.Dispose();
                _fontTabNormal.Dispose();
                _fontCardDiff.Dispose();
                _fontCardWord.Dispose();
                _fontBody.Dispose();
                _fontBodyBold.Dispose();
                _fontSuggest.Dispose();
                _fontSmall.Dispose();
                _fontSmallBold.Dispose();
                _fontInput.Dispose();
            }
            base.Dispose(disposing);
        }

        // ================= PUBLIC API FOR THISADDIN =================

        public void SetStyleMode(ProofingStyleMode mode)
        {
            _currentStyleMode = mode;
            UpdateStyleModeButtons();
            if (_activeTab == TaskPaneWorkspaceTab.Proofing && GetActiveFilteredItems().Count == 0)
            {
                RefreshProofingCardsFull();
            }
        }

        public void SetLexiconStats(int wordCount, int ruleCount)
        {
            _isEngineWarmingUp = false;
            _hasLexiconStats = true;
            _lastWordCount = wordCount;
            _lastOfficialCount = 0;
            _lastRuleCount = ruleCount;
            _lastRefCount = 0;
            _lastEncycCount = 0;
            RenderLexiconStatsLabel();
        }

        public void SetLexiconStats(int totalWordCount, int officialThatponCount, int ruleCount, int referenceCount = 0, int encyclopediaCount = 0)
        {
            _isEngineWarmingUp = false;
            _hasLexiconStats = true;
            _lastWordCount = totalWordCount;
            _lastOfficialCount = officialThatponCount;
            _lastRuleCount = ruleCount;
            _lastRefCount = referenceCount;
            _lastEncycCount = encyclopediaCount;
            RenderLexiconStatsLabel();
        }

        private void RenderLexiconStatsLabel()
        {
            if (_isEngineWarmingUp)
            {
                _lblLexiconStats.Text = UiLocalizer.Pick(
                    "Loading offline dictionary & lexicon... (Offline)",
                    "သတ်ပုံကျမ်းနှင့် စွယ်စုံအဘိဓာန် အသင့်ဖွင့်လှစ်နေပါသည်... (Offline)");
                return;
            }

            if (!_hasLexiconStats)
            {
                _lblLexiconStats.Text = UiLocalizer.Pick(
                    "Official Thatpon + Dictionary • Htet Yar Zar (KU)",
                    "သတ်ပုံကျမ်း + အဘိဓာန် • ထက်ရာဇာ (KU)");
                return;
            }

            if (_lastOfficialCount <= 0)
            {
                _lblLexiconStats.Text = UiLocalizer.Pick(
                    $"{_lastWordCount:N0} words • {_lastRuleCount:N0}+ rules (Offline)",
                    $"သတ်ပုံကျမ်း ဝေါဟာရ {_lastWordCount:N0} • စည်းမျဉ်း {_lastRuleCount:N0}+ (Offline)");
                return;
            }

            if (_lastEncycCount > 0)
            {
                _lblLexiconStats.Text = UiLocalizer.Pick(
                    $"Thatpon {_lastOfficialCount:N0} • Dict {_lastWordCount:N0} • Knowledge {_lastRefCount:N0} • Htet Yar Zar (KU)",
                    $"သတ်ပုံကျမ်း {_lastOfficialCount:N0} • အဘိဓာန် {_lastWordCount:N0} • ဗဟုသုတ {_lastRefCount:N0} • ထက်ရာဇာ (KU)");
            }
            else
            {
                _lblLexiconStats.Text = _lastRefCount > 0
                    ? UiLocalizer.Pick(
                        $"Thatpon {_lastOfficialCount:N0} • Total {_lastWordCount:N0} • Proverbs {_lastRefCount:N0} • Htet Yar Zar (KU)",
                        $"သတ်ပုံကျမ်း {_lastOfficialCount:N0} • စုစုပေါင်း {_lastWordCount:N0} • စကားပုံ {_lastRefCount:N0} • ထက်ရာဇာ (KU)")
                    : UiLocalizer.Pick(
                        $"Official Thatpon {_lastOfficialCount:N0} • Total {_lastWordCount:N0} • Htet Yar Zar (KU)",
                        $"သတ်ပုံကျမ်းဝင် {_lastOfficialCount:N0} • စုစုပေါင်း {_lastWordCount:N0} ပုဒ် • ထက်ရာဇာ (KU)");
            }
        }

        public void FocusDictionarySearchBox()
        {
            SwitchWorkspaceTab(TaskPaneWorkspaceTab.Dictionary);
            _txtDictionarySearch.Focus();
            _txtDictionarySearch.SelectAll();
        }

        private void SetDictionarySearchTextSilently(string? text)
        {
            _searchDebounceTimer.Stop();
            _suppressSearchTextChanged = true;
            try
            {
                string target = text ?? string.Empty;
                if (!string.Equals(_txtDictionarySearch.Text, target, StringComparison.Ordinal))
                {
                    _txtDictionarySearch.Text = target;
                }
            }
            finally
            {
                _suppressSearchTextChanged = false;
                _searchDebounceTimer.Stop();
            }
        }

        public void OpenDictionaryWithQuery(string query)
        {
            string cleaned = (query ?? string.Empty).Trim();
            _showingSavedBookmarksView = false;
            _dictCategoryFilter = DictionaryCategoryFilter.All;
            UpdateDictionaryCategoryStyles();
            SetDictionarySearchTextSilently(cleaned);
            if (_activeTab != TaskPaneWorkspaceTab.Dictionary)
            {
                SwitchWorkspaceTab(TaskPaneWorkspaceTab.Dictionary);
            }
            else
            {
                ExecuteDictionarySearchNow();
            }
        }

        public void OpenCustomWordsTab()
        {
            SwitchWorkspaceTab(TaskPaneWorkspaceTab.CustomWords);
            _txtNewCustomWord.Focus();
        }

        public void OpenToolkitTab()
        {
            SwitchWorkspaceTab(TaskPaneWorkspaceTab.Toolkit);
        }

        public bool IsDictionaryTabActive => _activeTab == TaskPaneWorkspaceTab.Dictionary;

        public void RefreshActiveTabAfterEngineReady()
        {
            UpdateWorkspaceTabStyles();
            if (_activeTab == TaskPaneWorkspaceTab.Dictionary)
            {
                ExecuteDictionarySearchNow();
            }
            else if (_activeTab == TaskPaneWorkspaceTab.CustomWords)
            {
                RenderCustomWordsView();
            }
            else if (_activeTab == TaskPaneWorkspaceTab.Toolkit)
            {
                _latestQualityReport = null;
                RenderToolkitWorkspaceView();
            }
            else
            {
                RefreshProofingCardsFull();
            }
        }

        public void UpdateQualityReport(DocumentQualityReport? report)
        {
            _latestQualityReport = report;
            if (report != null && report.OfficialLetterAudit != null)
            {
                _latestOfficialAudit = report.OfficialLetterAudit;
            }
            if (_activeTab == TaskPaneWorkspaceTab.Toolkit)
            {
                RenderToolkitWorkspaceView();
            }
        }

        public void SetEngineWarmupState()
        {
            _isEngineWarmingUp = true;
            RenderLexiconStatsLabel();
            if (_activeTab == TaskPaneWorkspaceTab.Proofing)
            {
                _lblSummary.Text = UiLocalizer.Pick(
                    "⟳ Connecting offline Myanmar dictionary engine...",
                    "⟳ Offline အဘိဓာန် အင်ဂျင်ကို စတင်ချိတ်ဆက်နေပါသည်...");
                _lblSummary.ForeColor = Color.FromArgb(24, 88, 182);
            }
        }

        private void ShowEcoModeDropdownMenu()
        {
            if (RequestSetEcoMode == null)
            {
                RequestCycleEcoMode?.Invoke();
                return;
            }

            _ecoModeMenu.Items.Clear();
            string autoLiveStatus = _lastEcoActive
                ? UiLocalizer.Pick("Eco Active Now", "ယခု ပေါ့ပါးစနစ် အသက်ဝင်နေသည်")
                : UiLocalizer.Pick("Fast Standby", "မြန်နှုန်းမြင့် အသင့်ရှိသည်");

            var miAuto = new ToolStripMenuItem(UiLocalizer.Pick(
                $"◐ Auto — Smart Balance (Recommended • {autoLiveStatus})",
                $"◐ Auto — အလိုအလျောက် ချိန်ညှိစနစ် (အကြံပြု • {autoLiveStatus})"))
            {
                Checked = _lastEcoPref == EcoModePreference.Auto,
                Font = _lastEcoPref == EcoModePreference.Auto ? _fontSmallBold : _fontSmall
            };
            miAuto.Click += (_, __) => RequestSetEcoMode?.Invoke(EcoModePreference.Auto);

            var miOn = new ToolStripMenuItem(UiLocalizer.Pick(
                "● Eco: On — Low CPU & RAM Saver (Battery / Small PC)",
                "● Eco: ဖွင့် — CPU နှင့် RAM အနည်းဆုံးသုံး (စက်မလေးစေရန်)"))
            {
                Checked = _lastEcoPref == EcoModePreference.AlwaysOn,
                Font = _lastEcoPref == EcoModePreference.AlwaysOn ? _fontSmallBold : _fontSmall
            };
            miOn.Click += (_, __) => RequestSetEcoMode?.Invoke(EcoModePreference.AlwaysOn);

            var miOff = new ToolStripMenuItem(UiLocalizer.Pick(
                "○ Eco: Off (Fast Mode) — Maximum Multi-Core Speed",
                "○ Eco: ပိတ် (Fast Mode) — အမြန်ဆုံး Multi-Core စွမ်းဆောင်ရည်"))
            {
                Checked = _lastEcoPref == EcoModePreference.Off,
                Font = _lastEcoPref == EcoModePreference.Off ? _fontSmallBold : _fontSmall
            };
            miOff.Click += (_, __) => RequestSetEcoMode?.Invoke(EcoModePreference.Off);

            _ecoModeMenu.Items.Add(miAuto);
            _ecoModeMenu.Items.Add(miOn);
            _ecoModeMenu.Items.Add(miOff);
            _ecoModeMenu.Show(_btnEcoMode, new Point(0, _btnEcoMode.Height));
        }

        public void SetEcoModeState(EcoModePreference preference, bool currentlyActive)
        {
            _lastEcoPref = preference;
            _lastEcoActive = currentlyActive;
            _btnEcoMode.Text = EcoPerformanceGovernor.FormatBadgeLabel(preference, currentlyActive);
            if (preference == EcoModePreference.AlwaysOn || currentlyActive)
            {
                _btnEcoMode.BackColor = Color.FromArgb(222, 247, 232);
                _btnEcoMode.ForeColor = Color.FromArgb(14, 108, 50);
                _btnEcoMode.FlatAppearance.BorderColor = Color.FromArgb(154, 216, 178);
            }
            else if (preference == EcoModePreference.Off)
            {
                _btnEcoMode.BackColor = Color.FromArgb(230, 242, 255);
                _btnEcoMode.ForeColor = Color.FromArgb(18, 78, 168);
                _btnEcoMode.FlatAppearance.BorderColor = Color.FromArgb(168, 202, 245);
            }
            else
            {
                _btnEcoMode.BackColor = Color.FromArgb(240, 245, 253);
                _btnEcoMode.ForeColor = Color.FromArgb(42, 68, 118);
                _btnEcoMode.FlatAppearance.BorderColor = Color.FromArgb(196, 212, 238);
            }
            _toolTip.SetToolTip(_btnEcoMode, EcoPerformanceGovernor.FormatTooltip(preference, currentlyActive));
        }

        public void UpdateScanProgress(int percent, string message)
        {
            int clamped = Math.Max(0, Math.Min(100, percent));
            _isScanning = true;
            string cleanMsg = (message ?? string.Empty).TrimStart('⏳', '⟳', ' ');
            string nextText = string.IsNullOrWhiteSpace(cleanMsg)
                ? UiLocalizer.Pick($"⟳ Scanning... ({clamped}%)", $"⟳ စစ်ဆေးနေသည်... ({clamped}%)")
                : $"⟳ {cleanMsg} ({clamped}%)";
            if (!string.Equals(_lblScanProgress.Text, nextText, StringComparison.Ordinal))
            {
                _lblScanProgress.Text = nextText;
            }
            if (!_pnlScanProgress.Visible)
            {
                _proofingToolbar.SuspendLayout();
                _pnlScanProgress.Visible = true;
                _proofingToolbar.ResumeLayout(true);
            }
        }

        public void SetScanOutcomeMetadata(WordScanOutcomeMetadata? metadata)
        {
            _lastScanOutcome = metadata;
            if (!_isScanning && _activeTab == TaskPaneWorkspaceTab.Proofing)
            {
                UpdateProofingSummaryText(GetActiveFilteredItems().Count);
            }
        }

        public void SetScanningState(bool isScanning)
        {
            bool changed = _isScanning != isScanning;
            _isScanning = isScanning;
            _proofingToolbar.SuspendLayout();
            try
            {
                if (_isScanning)
                {
                    _lblScanProgress.Text = UiLocalizer.Pick("⟳ Starting document scan...", "⟳ စာတမ်းကို စတင်စစ်ဆေးနေပါသည်...");
                    _pnlScanProgress.Visible = true;
                    _lblSummary.Text = UiLocalizer.Pick(
                        "⟳ Scanning document — visible page first, then full file...",
                        "⟳ ယခုမြင်ကွင်းနှင့် စာတမ်းတစ်ခုလုံးကို အမြန်စစ်ဆေးနေပါသည်...");
                    _lblSummary.ForeColor = Color.FromArgb(24, 88, 182);
                }
                else
                {
                    _pnlScanProgress.Visible = false;
                }
            }
            finally
            {
                _proofingToolbar.ResumeLayout(true);
            }

            if (changed && _activeTab == TaskPaneWorkspaceTab.Proofing && _allItems.All(i => i.IsResolved))
            {
                RefreshProofingCardsFull();
            }
        }

        public void RenderViewportPreviewDuringScan(IReadOnlyList<DocumentProofingItem> previewItems)
        {
            if (!_isScanning || previewItems == null || previewItems.Count == 0)
                return;

            var nextList = previewItems.Where(i => !i.IsResolved).ToList();
            if (nextList.Count == 0)
                return;

            _allItems = nextList;
            ResetProofingPagination();
            _lblSummary.Text = UiLocalizer.Pick(
                $"⟳ {nextList.Count} nearby found — finishing full document...",
                $"⟳ အနီး၌ ({nextList.Count}) ခု တွေ့ရှိ — တစ်ဖိုင်လုံး ဆက်စစ်နေသည်...");
            _lblSummary.ForeColor = Color.FromArgb(24, 88, 182);

            if (_activeTab == TaskPaneWorkspaceTab.Proofing)
            {
                _hasRenderedProofingOnce = true;
                RefreshProofingCardsFull();
            }
        }

        public void ShowToastBanner(string message, bool isSuccess = true)
        {
            if (string.IsNullOrWhiteSpace(message))
                return;

            _pnlToast.BackColor = isSuccess ? Color.FromArgb(226, 246, 233) : Color.FromArgb(254, 243, 224);
            _lblToast.ForeColor = isSuccess ? Color.FromArgb(18, 114, 50) : Color.FromArgb(158, 82, 0);
            _lblToast.MaximumSize = new Size(Math.Max(200, Width - 38), 0);
            _lblToast.Text = message;
            _pnlToast.Visible = true;

            _toastTimer.Stop();
            _toastTimer.Start();
        }

        private bool _hasRenderedProofingOnce;

        private static string BuildIssuesUiSignature(IReadOnlyList<DocumentProofingItem> activeItems)
        {
            if (activeItems.Count == 0)
                return "EMPTY";

            var sb = new System.Text.StringBuilder(activeItems.Count * 24);
            sb.Append(activeItems.Count);
            int cap = Math.Min(activeItems.Count, 80);
            for (int i = 0; i < cap; i++)
            {
                var it = activeItems[i];
                sb.Append('|').Append(it.CachedStart).Append(':').Append(it.Issue.OriginalText).Append(':').Append((int)it.Issue.IssueType);
            }
            return sb.ToString();
        }

        public void RenderIssues(IReadOnlyList<DocumentProofingItem> items)
        {
            bool wasScanning = _isScanning;
            _isScanning = false;
            _pnlScanProgress.Visible = false;

            var prevActive = _allItems.Where(i => !i.IsResolved).ToList();
            var nextList = items != null
                ? items.Where(i => !i.IsResolved).ToList()
                : new List<DocumentProofingItem>();

            bool unchanged = _hasRenderedProofingOnce &&
                             !wasScanning &&
                             _activeTab == TaskPaneWorkspaceTab.Proofing &&
                             _cardsPanel.Controls.Count > 0 &&
                             string.Equals(BuildIssuesUiSignature(prevActive), BuildIssuesUiSignature(nextList), StringComparison.Ordinal);

            _allItems = nextList;
            UpdateWorkspaceTabStyles();
            UpdateFilterButtonStyles();

            if (unchanged)
            {
                UpdateProofingSummaryText(GetActiveFilteredItems().Count);
                return;
            }

            if (wasScanning || prevActive.Count == 0 || nextList.Count == 0)
            {
                ResetProofingPagination();
            }
            if (_activeTab == TaskPaneWorkspaceTab.Proofing)
            {
                _hasRenderedProofingOnce = true;
                RefreshProofingCardsFull();
            }
        }

        // ================= WORKSPACE TAB & TOOLBAR STATE =================

        private void SwitchWorkspaceTab(TaskPaneWorkspaceTab tab)
        {
            if (_activeTab == tab && _cardsPanel.Controls.Count > 0)
            {
                UpdateWorkspaceTabStyles();
                return;
            }

            _activeTab = tab;
            _proofingToolbar.Visible = tab == TaskPaneWorkspaceTab.Proofing;
            _dictionaryToolbar.Visible = tab == TaskPaneWorkspaceTab.Dictionary;
            _toolkitToolbar.Visible = tab == TaskPaneWorkspaceTab.Toolkit;
            _customToolbar.Visible = tab == TaskPaneWorkspaceTab.CustomWords;

            UpdateWorkspaceTabStyles();

            switch (tab)
            {
                case TaskPaneWorkspaceTab.Proofing:
                    RefreshProofingCardsFull();
                    break;
                case TaskPaneWorkspaceTab.Dictionary:
                    TriggerBackgroundDictionaryPrewarmIfNeeded();
                    UpdateDictionaryNavButtons();
                    if (_showingSavedBookmarksView)
                        RenderSavedBookmarksView();
                    else
                        ExecuteDictionarySearchNow();
                    break;
                case TaskPaneWorkspaceTab.Toolkit:
                    RenderToolkitWorkspaceView();
                    break;
                case TaskPaneWorkspaceTab.CustomWords:
                    RenderCustomWordsView();
                    break;
            }
        }

        private void UpdateWorkspaceTabStyles()
        {
            int unresolvedCount = _allItems.Count(i => !i.IsResolved);
            _btnTabProofing.Text = UiLocalizer.Pick($"Proofing ({unresolvedCount})", $"စစ်ဆေး ({unresolvedCount})");
            _btnTabDictionary.Text = UiLocalizer.Pick("Dictionary", "အဘိဓာန်");
            _btnTabToolkit.Text = UiLocalizer.Pick("Toolkit", "ကိရိယာ");

            int customCount = RequestGetCustomWords?.Invoke()?.Count ?? 0;
            _btnTabCustom.Text = customCount > 0
                ? UiLocalizer.Pick($"Custom ({customCount})", $"မှတ်သား ({customCount})")
                : UiLocalizer.Pick("Custom", "မှတ်သား");

            ApplySegmentTabStyle(_btnTabProofing, _activeTab == TaskPaneWorkspaceTab.Proofing);
            ApplySegmentTabStyle(_btnTabDictionary, _activeTab == TaskPaneWorkspaceTab.Dictionary);
            ApplySegmentTabStyle(_btnTabToolkit, _activeTab == TaskPaneWorkspaceTab.Toolkit);
            ApplySegmentTabStyle(_btnTabCustom, _activeTab == TaskPaneWorkspaceTab.CustomWords);
        }

        private void UpdateCueBanners()
        {
            if (_txtDictionarySearch != null && _txtDictionarySearch.IsHandleCreated)
            {
                SendMessage(
                    _txtDictionarySearch.Handle,
                    EM_SETCUEBANNER,
                    (IntPtr)1,
                    UiLocalizer.Pick(
                        "Search English, Myanmar, Romanized (mingalaba), Zawgyi...",
                        "အင်္ဂလိပ်/မြန်မာ၊ Romanized (mingalaba)၊ ဇော်ဂျီ ရှာပါ..."));
            }

            if (_txtNewCustomWord != null && _txtNewCustomWord.IsHandleCreated)
            {
                SendMessage(
                    _txtNewCustomWord.Handle,
                    EM_SETCUEBANNER,
                    (IntPtr)1,
                    UiLocalizer.Pick(
                        "Enter a new custom Myanmar word...",
                        "ကိုယ်ပိုင်ဝေါဟာရ အသစ်ရိုက်ထည့်ပါ..."));
            }
        }

        private void ApplyStaticChromeLabelsAndTooltips()
        {
            _lblBrandTitle.Text = UiLocalizer.Pick("Myanmar Spell Checker", "မြန်မာစာ စာလုံးပေါင်းသတ်ပုံကျမ်း");
            RenderLexiconStatsLabel();

            string authorCreditTip = UiLocalizer.Pick(
                "Creator: Htet Yar Zar (ထက်ရာဇာ) • M.Sc. Part II Candidate in Geology, Department of Geology, Kyaukse University (Kyaukse, Myanmar)",
                "ဖန်တီးသူ - ထက်ရာဇာ (Htet Yar Zar) • M.Sc. Part II Candidate in Geology, ဘူမိဗေဒဌာန၊ ကျောက်ဆည်တက္ကသိုလ် (Kyaukse, Myanmar)");
            _toolTip.SetToolTip(_lblBrandTitle, authorCreditTip);
            _toolTip.SetToolTip(_lblLexiconStats, authorCreditTip);

            _btnLangToggle.Text = UiLocalizer.FormatLanguageBadge();
            _toolTip.SetToolTip(_btnLangToggle, UiLocalizer.FormatLanguageTooltip());

            _btnAboutLic.Text = UiLocalizer.Pick("ⓘ About", "ⓘ အချက်");
            _toolTip.SetToolTip(
                _btnAboutLic,
                UiLocalizer.Pick(
                    "About, Creator Attribution (Htet Yar Zar — Kyaukse University) & GNU GPL v3.0 Open-Source License",
                    "စနစ်အချက်အလက်၊ ဖန်တီးသူ (ထက်ရာဇာ — ကျောက်ဆည်တက္ကသိုလ်) နှင့် GNU GPL v3.0 Open-Source လိုင်စင်"));

            UpdateSlimButtonChrome();

            _btnStyleCasual.Text = UiLocalizer.Pick("Casual", "အရပ်သုံး");
            _toolTip.SetToolTip(
                _btnStyleCasual,
                UiLocalizer.Pick(
                    "Casual / social mode (tolerates informal spellings like တခု, ကျနော်, ဒါပေမယ့်, စျေး while catching real typos)",
                    "အရပ်သုံး စကားပြော/လူမှုကွန်ရက်စနစ် (တခု၊ ကျနော်၊ ဒါပေမယ့်၊ စျေး စသည်တို့ကို ခွင့်ပြုပြီး အမှားစစ်စစ်ကိုသာ ပြသည်)"));

            _btnStyleGeneral.Text = UiLocalizer.Pick("Standard", "စံသတ်ပုံ");
            _toolTip.SetToolTip(
                _btnStyleGeneral,
                UiLocalizer.Pick(
                    "General & business Myanmar spelling mode (allows everyday spoken particles like ပါတယ်, တွေ)",
                    "အများသုံး/လုပ်ငန်းသုံး စံသတ်ပုံစနစ် (ပါတယ်၊ တွေ စသည့် အပြောစကားများကို ခွင့်ပြုသည်)"));

            _btnStyleFormal.Text = UiLocalizer.Pick("Official", "ရုံးသုံး");
            _toolTip.SetToolTip(
                _btnStyleFormal,
                UiLocalizer.Pick(
                    "Formal ministry & literary mode (flags colloquial particles: ပါတယ် ➔ ပါသည်, တွေ ➔ များ)",
                    "အစိုးရရုံးသုံးနှင့် စာပေအရေးအသားစနစ် (ပါတယ် ➔ ပါသည်၊ တွေ ➔ များ ပါ စစ်ဆေးသည်)"));

            _btnScanAll.Text = UiLocalizer.Pick("Scan Doc", "စာတမ်းစစ်");
            _toolTip.SetToolTip(
                _btnScanAll,
                UiLocalizer.Pick(
                    "Scan entire document body, tables, headers, and footers",
                    "စာကိုယ်၊ ဇယားကွက်နှင့် ခေါင်းစီး/အောက်ခြေ အားလုံးကို စစ်ဆေးရန်"));

            _btnScanSelection.Text = UiLocalizer.Pick("Scan Sel", "ရွေးစစ်");
            _toolTip.SetToolTip(
                _btnScanSelection,
                UiLocalizer.Pick(
                    "Fast-scan only your highlighted selection/table (or current paragraph at cursor)",
                    "Highlight ရွေးထားသော စာသား/ဇယားကွက် (သို့မဟုတ် လက်ရှိစာပိုဒ်) ကိုသာ အမြန်စစ်ဆေးရန်"));

            _toolTip.SetToolTip(
                _btnFixAll,
                UiLocalizer.Pick(
                    "Open non-blocking live Review & Fix (document stays unlocked; dockable in pane)",
                    "စာတမ်းမပိတ်ဆို့ဘဲ တိုက်ရိုက် စိစစ်ပြင်ဆင်ရန် (ဘေးကွက်အတွင်းလည်း ထည့်သုံးနိုင်သည်)"));

            _btnClearLines.Text = UiLocalizer.Pick("Clear", "ရှင်း");
            _btnExportReport.Text = UiLocalizer.Pick("≡ Report ▾", "≡ အစီရင်ခံစာ ▾");
            _toolTip.SetToolTip(
                _btnExportReport,
                UiLocalizer.Pick(
                    "Export Confirmed Wrong vs. Suspicious report (.docx tables, HTML/PDF, or Copy Summary)",
                    "သေချာအမှား နှင့် သံသယစာလုံး အစီရင်ခံစာ ထုတ်ယူရန် (Word ဇယား၊ HTML/PDF သို့မဟုတ် အနှစ်ချုပ်ကူးယူရန်)"));
            _toolTip.SetToolTip(
                _btnClearLines,
                UiLocalizer.Pick(
                    "Remove temporary proofing underlines from the document",
                    "စာတမ်းပေါ်ရှိ စစ်ဆေးရေး မျဉ်းလှိုင်းများကို ဖယ်ရှားရန်"));

            _toolTip.SetToolTip(
                _btnFilterContext,
                UiLocalizer.Pick(
                    "Context Check (sentence-meaning warnings that require human review)",
                    "အနက်သံသယ စိစစ်ရန် (ဝါကျအနက်နှင့် တိုက်ဆိုင်စစ်ဆေးရမည့် စကားစပ်သတိပြုချက်များ)"));

            _toolTip.SetToolTip(_btnPrevIssue, UiLocalizer.Pick("Previous issue", "ရှေ့အမှားသို့ သွားရန်"));
            _toolTip.SetToolTip(_btnNextIssue, UiLocalizer.Pick("Next issue", "နောက်အမှားသို့ သွားရန်"));

            _btnStopScan.Text = UiLocalizer.Pick("■ Stop", "■ ရပ်မည်");
            _toolTip.SetToolTip(
                _btnStopScan,
                UiLocalizer.Pick(
                    "Stop the active scan immediately",
                    "လက်ရှိ စစ်ဆေးနေမှုကို ချက်ချင်းရပ်တန့်ရန် (စက်မလေးစေရန်)"));

            _btnLookupSelection.Text = UiLocalizer.Pick("Selection", "စာတမ်းမှယူ");
            _toolTip.SetToolTip(
                _btnLookupSelection,
                UiLocalizer.Pick(
                    "Look up the currently highlighted word from the document",
                    "စာတမ်းထဲ၌ ရွေးချယ်ထားသော (Highlight) ဝေါဟာရကို အဘိဓာန်၌ ချက်ချင်းရှာရန်"));

            _btnClearSearch.Text = UiLocalizer.Pick("Clear", "ရှင်းမည်");
            UpdateDictionaryNavButtons();

            _btnDictCatAll.Text = UiLocalizer.Pick("All", "အားလုံး");
            _btnDictCatThatpon.Text = UiLocalizer.Pick("Thatpon", "သတ်ပုံကျမ်း");
            _btnDictCatAbidan.Text = UiLocalizer.Pick("Dictionary", "အဘိဓာန်");
            _btnDictCatEncyc.Text = UiLocalizer.Pick("Encyclopedia", "စွယ်စုံဗဟုသုတ");
            _btnDictCatDomain.Text = UiLocalizer.Pick("Domains", "ပညာရပ်");
            _btnDictCatPropn.Text = UiLocalizer.Pick("Places/Names", "နိုင်ငံ/မြို့");
            _btnDictCatProverb.Text = UiLocalizer.Pick("Proverbs", "စကားပုံ");

            _lblToolkitSummary.Text = UiLocalizer.Pick(
                "Font Converter, Numerals/Kyat, Myanmar Calendar, Official Letters & Quality Audit",
                "ဖောင့်ပြောင်း၊ ဂဏန်း/ကျပ်ငွေ၊ မြန်မာသက္ကရာဇ်၊ ရုံးစာ နှင့် အရည်အသွေး စစ်ဆေးချက်");

            _btnAddCustomWord.Text = UiLocalizer.Pick("+ Add Word", "+ မှတ်သားမည်");
            _lblCustomSummary.Text = UiLocalizer.Pick(
                "Personal & Organization Custom Dictionary",
                "ကိုယ်ပိုင် / ရုံးသုံး မှတ်သားဝေါဟာရများ စာရင်း");

            UpdateCueBanners();
        }

        public void ApplyLocalization()
        {
            SuspendLayout();
            try
            {
                ApplyStaticChromeLabelsAndTooltips();
                SetEcoModeState(_lastEcoPref, _lastEcoActive);
                UpdateWorkspaceTabStyles();
                UpdateStyleModeButtons();
                UpdateFilterButtonStyles();
                UpdateDictionaryCategoryStyles();
            }
            finally
            {
                ResumeLayout(true);
            }

            switch (_activeTab)
            {
                case TaskPaneWorkspaceTab.Dictionary:
                    TriggerBackgroundDictionaryPrewarmIfNeeded();
                    UpdateDictionaryNavButtons();
                    if (_showingSavedBookmarksView)
                        RenderSavedBookmarksView();
                    else
                        ExecuteDictionarySearchNow();
                    break;
                case TaskPaneWorkspaceTab.Toolkit:
                    RenderToolkitWorkspaceView();
                    break;
                case TaskPaneWorkspaceTab.CustomWords:
                    RenderCustomWordsView();
                    break;
                default:
                    RefreshProofingCardsFull();
                    break;
            }
        }

        private void ApplySegmentTabStyle(Button btn, bool active)
        {
            btn.BackColor = active ? Color.FromArgb(22, 76, 162) : Color.FromArgb(236, 240, 247);
            btn.ForeColor = active ? Color.White : Color.FromArgb(52, 62, 78);
            btn.Font = active ? _fontTabActive : _fontTabNormal;
            btn.FlatAppearance.BorderColor = active ? Color.FromArgb(22, 76, 162) : Color.FromArgb(236, 240, 247);
        }

        // ================= SHARED STYLING & HIGH-DPI RESIZE HELPERS =================

        private FastCardContainer CreateStyledCardContainer(int cardWidth, Color leftAccentColor, DocumentProofingItem? isSelectableItem)
        {
            var card = new FastCardContainer
            {
                Width = cardWidth,
                MinimumSize = new Size(cardWidth, 0),
                MaximumSize = new Size(cardWidth, 0),
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = Color.White,
                Margin = new Padding(0, 0, 0, 10),
                Padding = new Padding(14, 10, 12, 10)
            };

            card.Paint += (s, e) =>
            {
                bool isSelected = isSelectableItem != null && ReferenceEquals(_selectedItem, isSelectableItem);

                using (var accentBrush = new SolidBrush(leftAccentColor))
                {
                    e.Graphics.FillRectangle(accentBrush, 0, 0, 4, card.Height);
                }

                Color frameColor = isSelected ? Color.FromArgb(24, 90, 188) : Color.FromArgb(218, 224, 235);
                float penWidth = isSelected ? 2F : 1F;
                using (var borderPen = new Pen(frameColor, penWidth))
                {
                    int offset = isSelected ? 1 : 0;
                    e.Graphics.DrawRectangle(borderPen, offset, offset, card.Width - 1 - (offset * 2), card.Height - 1 - (offset * 2));
                }
            };

            return card;
        }

        private int MeasureSingleLineLabelHeight(Font font, int extraLogicalPad = 6) =>
            UiFontCache.MeasureSingleLineLabelHeight(this, font, extraLogicalPad);

        private int MeasureSingleLineButtonHeight(Font font, int extraLogicalPad = 12) =>
            UiFontCache.MeasureSingleLineButtonHeight(this, font, extraLogicalPad);

        public bool NeedsDpiRefresh() => UiFontCache.GetEffectiveDpi(this) != _lastAppliedEffectiveDpi;

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (NeedsDpiRefresh())
            {
                ApplyDpiLayoutMetrics();
                _lastAppliedCardWidth = -1;
            }
            ResizeCardsToFitPanel();
        }

        public void RefreshDpiMetricsAndLayout()
        {
            if (NeedsDpiRefresh())
            {
                ApplyDpiLayoutMetrics();
                _lastAppliedCardWidth = -1;
            }
            ResizeCardsToFitPanel();
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            ApplyDpiLayoutMetrics();
            _lastAppliedCardWidth = -1;
            ResizeCardsToFitPanel();
            PerformLayout();
        }

        private void ApplyDpiLayoutMetrics()
        {
            if (_lblBrandTitle == null)
                return;

            _lastAppliedEffectiveDpi = UiFontCache.GetEffectiveDpi(this);
            SuspendLayout();
            try
            {
                _lblBrandTitle.Height = MeasureSingleLineLabelHeight(_fontBrandTitle, 6);
                _lblLexiconStats.Height = MeasureSingleLineLabelHeight(_fontBrandStats, 5);

                int brandPillH = MeasureSingleLineButtonHeight(_fontSmallBold, 10);
                _btnLangToggle.Height = brandPillH;
                _btnEcoMode.Height = brandPillH;
                _btnAboutLic.Height = brandPillH;
                _btnSlimHeader.Height = brandPillH;

                int tabBtnH = MeasureSingleLineButtonHeight(_fontTabActive, 12);
                _btnTabProofing.Height = tabBtnH;
                _btnTabDictionary.Height = tabBtnH;
                _btnTabToolkit.Height = tabBtnH;
                _btnTabCustom.Height = tabBtnH;

                int styleBtnH = MeasureSingleLineButtonHeight(_fontSmallBold, 11);
                _btnStyleCasual.Height = styleBtnH;
                _btnStyleGeneral.Height = styleBtnH;
                _btnStyleFormal.Height = styleBtnH;
                _lblStyleHint.Height = MeasureSingleLineLabelHeight(_fontBrandStats, 5);

                int actionBtnH = MeasureSingleLineButtonHeight(_fontSmallBold, 13);
                _btnScanAll.Height = actionBtnH;
                _btnScanSelection.Height = actionBtnH;
                _btnFixAll.Height = actionBtnH;
                _btnClearLines.Height = actionBtnH;

                int filterBtnH = MeasureSingleLineButtonHeight(_fontSmall, 10);
                _btnFilterAll.Height = filterBtnH;
                _btnFilterSpelling.Height = filterBtnH;
                _btnFilterGrammar.Height = filterBtnH;
                _btnFilterContext.Height = filterBtnH;
                _btnPrevIssue.Height = filterBtnH;
                _btnNextIssue.Height = filterBtnH;

                int scanBannerH = MeasureSingleLineButtonHeight(_fontSmallBold, 8);
                _lblScanProgress.Height = scanBannerH;
                _lblScanProgress.MinimumSize = new Size(0, scanBannerH);
                _btnStopScan.Height = scanBannerH;
                _lblSummary.Height = MeasureSingleLineLabelHeight(_fontSmallBold, 6);
                _btnExportReport.Height = filterBtnH;
                _lblDockedTitle.Height = filterBtnH;
                _btnDockedApply.Height = actionBtnH;

                int auxBtnH = MeasureSingleLineButtonHeight(_fontSmall, 11);
                _btnLookupSelection.Height = auxBtnH;
                _btnClearSearch.Height = auxBtnH;
                _btnAddCustomWord.Height = auxBtnH;

                _btnDictBack.Height = filterBtnH;
                _btnDictForward.Height = filterBtnH;
                _btnDictSaved.Height = filterBtnH;

                _btnDictCatAll.Height = filterBtnH;
                _btnDictCatThatpon.Height = filterBtnH;
                _btnDictCatAbidan.Height = filterBtnH;
                _btnDictCatEncyc.Height = filterBtnH;
                _btnDictCatDomain.Height = filterBtnH;
                _btnDictCatPropn.Height = filterBtnH;
                _btnDictCatProverb.Height = filterBtnH;

                int subSummaryH = MeasureSingleLineLabelHeight(_fontSmallBold, 5);
                _lblDictSummary.Height = subSummaryH;
                _lblToolkitSummary.Height = subSummaryH;
                _lblCustomSummary.Height = subSummaryH;
            }
            finally
            {
                ResumeLayout(true);
            }
        }

        private static Button CreateToolbarSlotButton(string text, Color backColor, Color foreColor, Color borderColor, Font font, int slotHeight)
        {
            var btn = new Button
            {
                Text = text,
                AutoSize = false,
                AutoEllipsis = true,
                Height = slotHeight,
                Dock = DockStyle.Fill,
                BackColor = backColor,
                ForeColor = foreColor,
                FlatStyle = FlatStyle.Flat,
                Font = font,
                Margin = new Padding(2, 1, 2, 1),
                Padding = new Padding(2, 0, 2, 0),
                TextAlign = ContentAlignment.MiddleCenter,
                Cursor = Cursors.Hand,
                UseMnemonic = false
            };
            btn.FlatAppearance.BorderColor = borderColor;
            btn.FlatAppearance.BorderSize = 1;
            return btn;
        }

        private static Button CreatePillButton(string text, Color backColor, Color foreColor, Color borderColor, Font font)
        {
            var btn = new Button
            {
                Text = text,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                AutoEllipsis = true,
                Dock = DockStyle.Fill,
                BackColor = backColor,
                ForeColor = foreColor,
                FlatStyle = FlatStyle.Flat,
                Font = font,
                Margin = new Padding(2, 2, 2, 2),
                Padding = new Padding(4, 4, 4, 4),
                TextAlign = ContentAlignment.MiddleCenter,
                Cursor = Cursors.Hand,
                UseMnemonic = false
            };
            btn.FlatAppearance.BorderColor = borderColor;
            btn.FlatAppearance.BorderSize = 1;
            return btn;
        }

        private int GetTargetCardWidth(bool reserveScrollbarForMultipleCards = false)
        {
            int clientW = _cardsPanel.ClientSize.Width;
            if (clientW <= 80)
            {
                clientW = Width > 80 ? Width - 22 : 390;
            }
            else if (reserveScrollbarForMultipleCards && !_cardsPanel.VerticalScroll.Visible)
            {
                clientW -= SystemInformation.VerticalScrollBarWidth;
            }

            return Math.Max(180, clientW - 24);
        }

        private void ResizeCardsToFitPanel()
        {
            int currentDpi = UiFontCache.GetEffectiveDpi(this);
            if (currentDpi != _lastAppliedEffectiveDpi)
            {
                ApplyDpiLayoutMetrics();
                _lastAppliedCardWidth = -1;
            }

            int targetWidth = GetTargetCardWidth();
            int ctrlCount = _cardsPanel.Controls.Count;
            if (Math.Abs(targetWidth - _lastAppliedCardWidth) <= 1 && ctrlCount == _lastAppliedControlCount)
                return;

            _lastAppliedCardWidth = targetWidth;
            _lastAppliedControlCount = ctrlCount;
            int innerWrap = Math.Max(180, targetWidth - 32);

            _cardsPanel.SuspendLayout();
            try
            {
                foreach (Control ctrl in _cardsPanel.Controls)
                {
                    ctrl.SuspendLayout();
                    try
                    {
                        UpdateDynamicWrapControls(ctrl, innerWrap);
                        if (ctrl.MinimumSize.Width != targetWidth)
                            ctrl.MinimumSize = new Size(targetWidth, 0);
                        if (ctrl.MaximumSize.Width != targetWidth)
                            ctrl.MaximumSize = new Size(targetWidth, 0);
                        if (ctrl.Width != targetWidth)
                            ctrl.Width = targetWidth;
                    }
                    finally
                    {
                        ctrl.ResumeLayout(false);
                    }
                }
            }
            finally
            {
                _cardsPanel.ResumeLayout(true);
            }
        }

        private static void UpdateDynamicWrapControls(Control parent, int maxInnerWidth)
        {
            foreach (Control child in parent.Controls)
            {
                if (Equals(child.Tag, WrapTag))
                {
                    if (child.MaximumSize.Width != maxInnerWidth)
                        child.MaximumSize = new Size(maxInnerWidth, 0);
                }
                else if (child is Button btn && btn.MaximumSize.Width > 0 && btn.MaximumSize.Width != maxInnerWidth)
                {
                    btn.MaximumSize = new Size(maxInnerWidth, 0);
                }

                if (child.HasChildren)
                {
                    UpdateDynamicWrapControls(child, maxInnerWidth);
                }
            }
        }

        private void DisposeAndClearCardsPanel()
        {
            _lastAppliedCardWidth = -1;
            _lastAppliedControlCount = -1;
            int count = _cardsPanel.Controls.Count;
            if (count == 0)
                return;

            var snapshot = new Control[count];
            _cardsPanel.Controls.CopyTo(snapshot, 0);
            _cardsPanel.Controls.Clear();
            for (int i = 0; i < snapshot.Length; i++)
            {
                snapshot[i]?.Dispose();
            }
        }

        private void OnToastTimerTick(object? sender, EventArgs e)
        {
            _toastTimer.Stop();
            if (!_pnlToast.IsDisposed)
            {
                _pnlToast.Visible = false;
            }
        }
    }
}
