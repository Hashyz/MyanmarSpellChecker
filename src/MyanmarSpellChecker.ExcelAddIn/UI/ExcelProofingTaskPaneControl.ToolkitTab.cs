using System;
using System.Drawing;
using System.Windows.Forms;
using MyanmarSpellChecker.Core.Localization;
using MyanmarSpellChecker.Core.Official;

namespace MyanmarSpellChecker.ExcelAddIn.UI
{
    public sealed partial class ExcelProofingTaskPaneControl
    {
        private void RenderToolkitWorkspace()
        {
            _cardsPanel.SuspendLayout();
            DisposeAndClearCardsPanel();

            int cardWidth = GetTargetCardWidth();
            int innerWrap = Math.Max(180, cardWidth - 32);

            if (_latestQualityReport == null && RequestRefreshQualityReport != null)
            {
                try { _latestQualityReport = RequestRefreshQualityReport.Invoke(); } catch { }
            }

            // 1. Quality Scorecard Card
            _cardsPanel.Controls.Add(BuildQualityScoreCard(cardWidth, innerWrap));

            // 2. Formula-Safe Batch Cell Converter Card
            _cardsPanel.Controls.Add(BuildBatchCellToolkitCard(cardWidth, innerWrap));

            // 2A-0. Screen Wavy Underlines — Show / Hide (Session) Card
            _cardsPanel.Controls.Add(BuildExcelWavyUnderlinesCard(cardWidth, innerWrap));

            // 2A. ZWSP & VLOOKUP / PivotTable Formula-Integrity Studio Card
            _cardsPanel.Controls.Add(BuildExcelZwspStudioCard(cardWidth, innerWrap));

            // 3. Kyat Lakh Accounting Converter Card (Excel Budget / Voucher Favorite!)
            _cardsPanel.Controls.Add(BuildKyatLakhConverterCard(cardWidth, innerWrap));

            // 4. Myanmar Traditional Calendar Card
            _cardsPanel.Controls.Add(BuildMyanmarCalendarCard(cardWidth, innerWrap));

            _cardsPanel.ResumeLayout(true);
        }

        private Control BuildQualityScoreCard(int cardWidth, int innerWrap)
        {
            DocumentQualityReport rep = _latestQualityReport ?? new DocumentQualityReport();
            Color stripe = rep.OverallScore >= 90
                ? Color.FromArgb(16, 124, 65)
                : (rep.OverallScore >= 75 ? Color.FromArgb(24, 90, 188) : Color.FromArgb(217, 138, 18));

            var card = CreateStyledCardContainer(cardWidth, stripe);
            int r = 0;

            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(new Label
            {
                Text = UiLocalizer.Pick(
                    $"★ Excel Myanmar Quality Score — {rep.OverallScore}% ({rep.LocalizedGradeLabel})",
                    $"★ Excel မြန်မာစာ အရည်အသွေး — {rep.OverallScore}% ({rep.LocalizedGradeLabel})"),
                Font = _fontBodyBold,
                ForeColor = stripe,
                AutoSize = true,
                MaximumSize = new Size(innerWrap, 0),
                Tag = WrapTag,
                Margin = new Padding(0, 0, 0, 4)
            }, 0, r++);

            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(new Label
            {
                Text = UiLocalizer.Pick(
                    $"• Unicode Purity: {rep.UnicodePurityPercent:0.#}%   |   Formal Register: {rep.FormalRegisterPercent:0.#}%\n• Syllables: {rep.MyanmarSyllableCount:N0}   |   Spelling: {rep.SpellingIssueCount}   |   Grammar: {rep.GrammarIssueCount}   |   Context: {rep.ContextWarningCount}",
                    $"• Unicode စံနှုန်းသန့်စင်မှု: {rep.UnicodePurityPercent:0.#}%   |   ရုံးသုံးဟန်: {rep.FormalRegisterPercent:0.#}%\n• ဝဏ္ဏရေ: {rep.MyanmarSyllableCount:N0}   |   သတ်ပုံ: {rep.SpellingIssueCount}   |   သဒ္ဒါ: {rep.GrammarIssueCount}   |   အနက်သံသယ: {rep.ContextWarningCount}"),
                Font = _fontSmall,
                ForeColor = Color.FromArgb(56, 68, 84),
                AutoSize = true,
                MaximumSize = new Size(innerWrap, 0),
                Tag = WrapTag,
                Margin = new Padding(0, 0, 0, 6)
            }, 0, r++);

            var btnRow = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                RowCount = 1
            };
            btnRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 44F));
            btnRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 56F));
            btnRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var btnRefresh = CreateActionButton(
                UiLocalizer.Pick("↻ Recalculate", "↻ အမှတ်ပြန်တွက်"),
                Color.FromArgb(242, 245, 250),
                Color.FromArgb(36, 52, 76),
                Color.FromArgb(210, 218, 232),
                _fontBrandStats);
            btnRefresh.Margin = new Padding(0, 0, 4, 0);
            btnRefresh.Click += (s, e) =>
            {
                _latestQualityReport = RequestRefreshQualityReport?.Invoke();
                RenderToolkitWorkspace();
            };

            var btnExport = CreateActionButton(
                UiLocalizer.Pick("↓ Export A4 Report (.docx)", "↓ A4 အစီရင်ခံစာ (.docx)"),
                Color.FromArgb(16, 124, 65),
                Color.White,
                Color.FromArgb(14, 102, 53),
                _fontBrandStats);
            btnExport.Click += (s, e) => RequestExportAuditWorkbook?.Invoke();

            btnRow.Controls.Add(btnRefresh, 0, 0);
            btnRow.Controls.Add(btnExport, 1, 0);
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(btnRow, 0, r++);

            return card;
        }

        private Control BuildExcelWavyUnderlinesCard(int cardWidth, int innerWrap)
        {
            Color accent = _isVisualUnderlineEnabled ? Color.FromArgb(24, 90, 188) : Color.FromArgb(180, 114, 8);
            var card = CreateStyledCardContainer(cardWidth, accent);
            int r = 0;

            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(new Label
            {
                Text = UiLocalizer.Pick(
                    "✦ Screen Wavy Underlines — Show / Hide (Session)",
                    "✦ ဖန်သားပြင် မျဉ်းလှိုင်းများ ပြ/ဖျောက် (ယခုအကြိမ်)"),
                Font = _fontBodyBold,
                ForeColor = Color.FromArgb(18, 48, 104),
                AutoSize = true,
                MaximumSize = new Size(innerWrap, 0),
                Tag = WrapTag,
                Margin = new Padding(0, 0, 0, 4)
            }, 0, r++);

            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(new Label
            {
                Text = _isVisualUnderlineEnabled
                    ? UiLocalizer.Pick(
                        "● Status: SHOWN (screen-only overlay — cell text color & saved .xlsx files are never modified)",
                        "● အခြေအနေ — ပြသထားသည် (.xlsx ဖိုင်နှင့် Cell အရောင်ကို လုံးဝ မပြောင်းလဲပါ)")
                    : UiLocalizer.Pick(
                        "◌ Status: HIDDEN for this session (Proofing cards stay active; resets to Shown on restart)",
                        "◌ အခြေအနေ — ယခုအကြိမ် ဖျောက်ထားသည် (စစ်ဆေးရေးကတ်များ ပုံမှန်အလုပ်လုပ်သည်)"),
                Font = _fontSmallBold,
                ForeColor = _isVisualUnderlineEnabled ? Color.FromArgb(18, 96, 52) : Color.FromArgb(113, 63, 18),
                BackColor = _isVisualUnderlineEnabled ? Color.FromArgb(236, 250, 242) : Color.FromArgb(254, 249, 195),
                AutoSize = true,
                MaximumSize = new Size(innerWrap, 0),
                Tag = WrapTag,
                Dock = DockStyle.Fill,
                Padding = new Padding(6, 4, 6, 4),
                Margin = new Padding(0, 0, 0, 6)
            }, 0, r++);

            var btnToggle = CreateActionButton(
                _isVisualUnderlineEnabled
                    ? UiLocalizer.Pick("◌ Hide Screen Wavy Underlines (Keep Cards)", "◌ မျဉ်းလှိုင်းများ ဖျောက်ထားမည် (ကတ်များ ဆက်ပြမည်)")
                    : UiLocalizer.Pick("● Show Screen Wavy Underlines", "● မျဉ်းလှိုင်းများ ပြန်ပြမည်"),
                _isVisualUnderlineEnabled ? Color.FromArgb(236, 245, 255) : Color.FromArgb(24, 90, 188),
                _isVisualUnderlineEnabled ? Color.FromArgb(20, 74, 158) : Color.White,
                _isVisualUnderlineEnabled ? Color.FromArgb(186, 212, 246) : Color.FromArgb(20, 76, 162),
                _fontSmallBold);
            btnToggle.Click += (s, e) => RequestToggleVisualUnderlines?.Invoke(!_isVisualUnderlineEnabled);
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(btnToggle, 0, r++);
            return card;
        }

        private Control BuildBatchCellToolkitCard(int cardWidth, int innerWrap)
        {
            var card = CreateStyledCardContainer(cardWidth, Color.FromArgb(24, 90, 188));
            int r = 0;

            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(new Label
            {
                Text = UiLocalizer.Pick(
                    "⚙ Batch Cell Text Converters (Formula-Safe + Undo)",
                    "⚙ ဇယားကွက် စာသားပြောင်းလဲရေး ကိရိယာများ (Formula-Safe + Undo)"),
                Font = _fontBodyBold,
                ForeColor = Color.FromArgb(18, 48, 104),
                AutoSize = true,
                MaximumSize = new Size(innerWrap, 0),
                Tag = WrapTag,
                Margin = new Padding(0, 0, 0, 5)
            }, 0, r++);

            var scopeToggle = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                RowCount = 1,
                BackColor = Color.FromArgb(238, 242, 249),
                Padding = new Padding(2),
                Margin = new Padding(0, 0, 0, 6)
            };
            scopeToggle.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            scopeToggle.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            scopeToggle.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var btnFullSheet = CreateTabSegmentButton(UiLocalizer.Pick("Entire Active Sheet", "လက်ရှိ Sheet အားလုံး"));
            var btnSelOnly = CreateTabSegmentButton(UiLocalizer.Pick("Selection Only", "ရွေးထားကွက်သာ (Selection)"));
            StyleSegment(btnFullSheet, !_toolkitSelectionOnly, Color.FromArgb(24, 90, 188));
            StyleSegment(btnSelOnly, _toolkitSelectionOnly, Color.FromArgb(24, 90, 188));

            btnFullSheet.Click += (s, e) =>
            {
                _toolkitSelectionOnly = false;
                RenderToolkitWorkspace();
            };
            btnSelOnly.Click += (s, e) =>
            {
                _toolkitSelectionOnly = true;
                RenderToolkitWorkspace();
            };
            scopeToggle.Controls.Add(btnFullSheet, 0, 0);
            scopeToggle.Controls.Add(btnSelOnly, 1, 0);
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(scopeToggle, 0, r++);

            var btnFont = CreateActionButton(
                "WinInnwa / Zawgyi  ➔  Pyidaungsu Unicode",
                Color.FromArgb(238, 244, 255),
                Color.FromArgb(18, 68, 148),
                Color.FromArgb(188, 210, 245),
                _fontSmallBold);
            btnFont.Margin = new Padding(0, 0, 0, 5);
            btnFont.Click += (s, e) => RequestConvertLegacyFonts?.Invoke(_toolkitSelectionOnly);
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(btnFont, 0, r++);

            var btnRepairPdf = CreateActionButton(
                UiLocalizer.Pick(
                    "✦ Repair Garbled PDF Text  ➔  Pyidaungsu",
                    "✦ PDF စာသားပျက်  ➔  Pyidaungsu ပြန်လည်တည်ဆောက်မည်"),
                Color.FromArgb(14, 116, 108),
                Color.White,
                Color.FromArgb(10, 96, 88),
                _fontSmallBold);
            btnRepairPdf.Margin = new Padding(0, 0, 0, 5);
            btnRepairPdf.Click += (s, e) => RequestRepairBrokenPdfText?.Invoke(_toolkitSelectionOnly);
            _toolTip.SetToolTip(
                btnRepairPdf,
                UiLocalizer.Pick(
                    "Reconstructs garbled Burmese PDF copy-paste (e.g. ကကီေး ➔ ကြီး, ပပည်ရ ာင်စု ➔ ပြည်ထောင်စု, ဥပရေ ➔ ဥပဒေ) while strictly protecting Excel formulas (↶ Undo available)",
                    "Excel Formula ကွက်များကို မထိခိုက်စေဘဲ PDF စာသားပျက်များ (ဥပမာ ကကီေး ➔ ကြီး) ကို Pyidaungsu ယူနီကုဒ်အမှန်သို့ ပြန်လည်တည်ဆောက်ပေးသည်"));
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(btnRepairPdf, 0, r++);

            var btnPasteClean = CreateActionButton(
                UiLocalizer.Pick(
                    "❖ Paste Clean from Clipboard (PDF / Zawgyi)",
                    "❖ Clipboard မှ သန့်စင်ပြီး အကွက်ထဲ ကူးထည့်မည်"),
                Color.FromArgb(234, 247, 245),
                Color.FromArgb(12, 96, 88),
                Color.FromArgb(172, 222, 214),
                _fontSmallBold);
            btnPasteClean.Margin = new Padding(0, 0, 0, 5);
            btnPasteClean.Click += (s, e) => RequestPasteCleanClipboard?.Invoke();
            _toolTip.SetToolTip(
                btnPasteClean,
                UiLocalizer.Pick(
                    "Repairs garbled PDF or Zawgyi text (single cell or tab-separated rows) from Clipboard and pastes clean Pyidaungsu without overwriting formulas (↶ Undo available)",
                    "Clipboard ထဲရှိ PDF စာသားပျက် သို့မဟုတ် ဇော်ဂျီဇယားကွက်များကို သန့်စင်ပြုပြင်၍ Formula မပျက်စေဘဲ ကူးထည့်ပေးသည်"));
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(btnPasteClean, 0, r++);

            var numGrid = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                RowCount = 1,
                Margin = new Padding(0, 0, 0, 5)
            };
            numGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52F));
            numGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48F));
            numGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var btnToMm = CreateActionButton(
                UiLocalizer.Pick("0-9 ➔ ၀-၉ (Text Cells)", "0-9 ➔ ၀-၉ (စာသားကွက်)"),
                Color.FromArgb(244, 247, 252),
                Color.FromArgb(34, 48, 68),
                Color.FromArgb(210, 218, 232),
                _fontBrandStats);
            btnToMm.Margin = new Padding(0, 0, 3, 0);
            btnToMm.Click += (s, e) => RequestFormatNumerals?.Invoke(true, _toolkitSelectionOnly);

            var btnToAscii = CreateActionButton(
                UiLocalizer.Pick("၀-၉ ➔ 0-9 (Text Cells)", "၀-၉ ➔ 0-9 (စာသားကွက်)"),
                Color.FromArgb(244, 247, 252),
                Color.FromArgb(34, 48, 68),
                Color.FromArgb(210, 218, 232),
                _fontBrandStats);
            btnToAscii.Margin = new Padding(2, 0, 0, 0);
            btnToAscii.Click += (s, e) => RequestFormatNumerals?.Invoke(false, _toolkitSelectionOnly);

            numGrid.Controls.Add(btnToMm, 0, 0);
            numGrid.Controls.Add(btnToAscii, 1, 0);
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(numGrid, 0, r++);

            var btnRewrite = CreateActionButton(
                UiLocalizer.Pick(
                    "Colloquial (ပါတယ်/တွေ)  ➔  Formal Official Style",
                    "စကားပြောဟန် (ပါတယ်/တွေ)  ➔  ရုံးသုံးစာပေဟန်"),
                Color.FromArgb(234, 246, 239),
                Color.FromArgb(16, 98, 52),
                Color.FromArgb(182, 222, 196),
                _fontSmallBold);
            btnRewrite.Margin = new Padding(0, 0, 0, 5);
            btnRewrite.Click += (s, e) => RequestRewriteToOfficialStyle?.Invoke(_toolkitSelectionOnly);
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(btnRewrite, 0, r++);

            var btnPunct = CreateActionButton(
                UiLocalizer.Pick(
                    "Clean Punctuation (၊ / ။) & Hidden ZWSP",
                    "ပုဒ်ဖြတ်ပုဒ်ရပ် (၊ / ။) နှင့် မမြင်ရသော ZWSP သန့်စင်မည်"),
                Color.FromArgb(246, 248, 252),
                Color.FromArgb(46, 58, 76),
                Color.FromArgb(212, 220, 232),
                _fontBrandStats);
            btnPunct.Click += (s, e) => RequestFormatPunctuation?.Invoke(_toolkitSelectionOnly);
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(btnPunct, 0, r++);

            return card;
        }

        private Control BuildExcelZwspStudioCard(int cardWidth, int innerWrap)
        {
            DocumentQualityReport rep = _latestQualityReport ?? new DocumentQualityReport();
            Color accent = rep.HiddenZeroWidthCount > 0
                ? Color.FromArgb(180, 114, 8)
                : Color.FromArgb(16, 124, 65);

            var card = CreateStyledCardContainer(cardWidth, accent);
            int r = 0;

            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(new Label
            {
                Text = UiLocalizer.Pick(
                    "ZWSP Cleaner — Protect VLOOKUP, XLOOKUP & PivotTables",
                    "မမြင်ရသော ZWSP သန့်စင်စက် — VLOOKUP နှင့် PivotTable ကာကွယ်စနစ်"),
                Font = _fontBodyBold,
                ForeColor = Color.FromArgb(16, 68, 48),
                AutoSize = true,
                MaximumSize = new Size(innerWrap, 0),
                Tag = WrapTag,
                Margin = new Padding(0, 0, 0, 4)
            }, 0, r++);

            string statusText = rep.HiddenZeroWidthCount == 0
                ? UiLocalizer.Pick(
                    "✓ Hidden ZWSP Status: 0 found — all text cells match cleanly in VLOOKUP / PivotTables.",
                    "✓ မမြင်ရသော ZWSP အခြေအနေ — (၀) လုံး (VLOOKUP နှင့် PivotTable အတွက် ၁၀၀% သန့်စင်သည်)။")
                : UiLocalizer.Pick(
                    $"⚠ Hidden ZWSP Detected: {rep.HiddenZeroWidthCount:N0} char(s) — can cause silent #N/A in VLOOKUP/XLOOKUP & duplicate PivotTable rows!",
                    $"⚠ မမြင်ရသော ZWSP တွေ့ရှိချက် — ({rep.HiddenZeroWidthCount:N0}) လုံး (VLOOKUP #N/A အမှားနှင့် PivotTable စာရင်းထပ်ခြင်း ဖြစ်စေနိုင်သည်)!");

            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(new Label
            {
                Text = statusText,
                Font = _fontSmallBold,
                ForeColor = rep.HiddenZeroWidthCount > 0 ? Color.FromArgb(113, 63, 18) : Color.FromArgb(16, 98, 52),
                BackColor = rep.HiddenZeroWidthCount > 0 ? Color.FromArgb(254, 249, 195) : Color.FromArgb(234, 248, 240),
                AutoSize = true,
                MaximumSize = new Size(innerWrap, 0),
                Tag = WrapTag,
                Dock = DockStyle.Fill,
                Padding = new Padding(6, 4, 6, 4),
                Margin = new Padding(0, 0, 0, 6)
            }, 0, r++);

            var btnStripZwsp = CreateActionButton(
                UiLocalizer.Pick(
                    "✨ Strip All Hidden ZWSP (Fix VLOOKUP / PivotTables)",
                    "✨ မမြင်ရသော ZWSP အားလုံး ဖယ်ရှားမည် (VLOOKUP / PivotTable ကာကွယ်ရန်)"),
                Color.FromArgb(16, 118, 62),
                Color.White,
                Color.FromArgb(14, 98, 50),
                _fontSmallBold);
            btnStripZwsp.Click += (s, e) => RequestStripAllZwsp?.Invoke(_toolkitSelectionOnly);
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(btnStripZwsp, 0, r++);

            return card;
        }

        private Control BuildKyatLakhConverterCard(int cardWidth, int innerWrap)
        {
            var card = CreateStyledCardContainer(cardWidth, Color.FromArgb(16, 124, 65));
            int r = 0;

            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(new Label
            {
                Text = UiLocalizer.Pick(
                    "Ks Kyat Lakh / Million Financial Words Converter",
                    "Ks ကျပ်ငွေ (သိန်း/သန်း) ဘဏ္ဍာရေး စာသားပြောင်းစက်"),
                Font = _fontBodyBold,
                ForeColor = Color.FromArgb(16, 96, 50),
                AutoSize = true,
                MaximumSize = new Size(innerWrap, 0),
                Tag = WrapTag,
                Margin = new Padding(0, 0, 0, 5)
            }, 0, r++);

            var inputRow = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                RowCount = 1,
                Margin = new Padding(0, 0, 0, 5)
            };
            inputRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62F));
            inputRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38F));
            inputRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var txtNum = new TextBox
            {
                Text = _numberInputSample,
                Font = _fontInput,
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 2, 4, 2)
            };

            var lblResult = new Label
            {
                Font = _fontBodyBold,
                ForeColor = Color.FromArgb(16, 98, 52),
                BackColor = Color.FromArgb(236, 248, 240),
                AutoSize = true,
                MaximumSize = new Size(innerWrap, 0),
                Tag = WrapTag,
                Dock = DockStyle.Fill,
                Padding = new Padding(8, 6, 8, 6),
                Margin = new Padding(0, 0, 0, 5)
            };

            void RefreshKyatOutput()
            {
                _numberInputSample = txtNum.Text;
                NumberConversionResult conv = MyanmarNumberToWordsConverter.Convert(_numberInputSample, _numberMode);
                lblResult.Text = conv.Success ? conv.BurmeseWords : conv.ErrorMessage;
                lblResult.ForeColor = conv.Success ? Color.FromArgb(16, 98, 52) : Color.FromArgb(168, 36, 36);
            }

            txtNum.TextChanged += (s, e) => RefreshKyatOutput();

            var btnReadCell = CreateActionButton(
                UiLocalizer.Pick("⚡ Read Cell", "⚡ ရွေးကွက်မှဖတ်"),
                Color.FromArgb(238, 245, 255),
                Color.FromArgb(20, 74, 158),
                Color.FromArgb(192, 212, 245),
                _fontBrandStats);
            btnReadCell.Click += (s, e) =>
            {
                string cellNum = RequestGetSelectedNumericText?.Invoke() ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(cellNum))
                {
                    txtNum.Text = cellNum;
                }
                else
                {
                    ShowToastBanner(UiLocalizer.Pick(
                        "⚠ Please select an Excel cell containing a number first.",
                        "⚠ ကျေးဇူးပြု၍ Excel ထဲမှ ကိန်းဂဏန်းပါသော အကွက်ကို အရင်နှိပ်ရွေးပါ။"), isSuccess: false);
                }
            };

            inputRow.Controls.Add(txtNum, 0, 0);
            inputRow.Controls.Add(btnReadCell, 1, 0);
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(inputRow, 0, r++);

            var modeFlow = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Margin = new Padding(0, 0, 0, 4)
            };
            var btnLakh = CreatePillButton(
                UiLocalizer.Pick("Kyat Lakh Mode", "ကျပ်သိန်းစနစ်"),
                _numberMode == NumberConversionMode.BankingKyatLakh ? Color.FromArgb(16, 124, 65) : Color.FromArgb(242, 245, 250),
                _numberMode == NumberConversionMode.BankingKyatLakh ? Color.White : Color.FromArgb(52, 64, 82),
                Color.FromArgb(198, 212, 228),
                _fontBrandStats);
            var btnCard = CreatePillButton(
                UiLocalizer.Pick("Standard Million Mode", "သန်းစနစ် (ရိုးရိုး)"),
                _numberMode == NumberConversionMode.GeneralCardinal ? Color.FromArgb(16, 124, 65) : Color.FromArgb(242, 245, 250),
                _numberMode == NumberConversionMode.GeneralCardinal ? Color.White : Color.FromArgb(52, 64, 82),
                Color.FromArgb(198, 212, 228),
                _fontBrandStats);

            btnLakh.Click += (s, e) => { _numberMode = NumberConversionMode.BankingKyatLakh; RenderToolkitWorkspace(); };
            btnCard.Click += (s, e) => { _numberMode = NumberConversionMode.GeneralCardinal; RenderToolkitWorkspace(); };
            modeFlow.Controls.Add(btnLakh);
            modeFlow.Controls.Add(btnCard);
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(modeFlow, 0, r++);

            RefreshKyatOutput();
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(lblResult, 0, r++);

            var actFlow = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink
            };
            var btnCopyWords = CreatePillButton(
                UiLocalizer.Pick("Copy Text", "စာသား ကူးယူ (Copy)"),
                Color.FromArgb(242, 245, 250),
                Color.FromArgb(44, 56, 74),
                Color.FromArgb(212, 220, 232),
                _fontBrandStats);
            btnCopyWords.Click += (s, e) =>
            {
                var conv = MyanmarNumberToWordsConverter.Convert(txtNum.Text, _numberMode);
                if (conv.Success)
                {
                    try
                    {
                        Clipboard.SetText(conv.BurmeseWords);
                        ShowToastBanner(UiLocalizer.Pick(
                            "✓ Copied Myanmar amount words to clipboard.",
                            "✓ ငွေပမာဏ စာသားကို ကူးယူပြီးပါပြီ။"));
                    }
                    catch { }
                }
            };
            var btnInsertWords = CreatePillButton(
                UiLocalizer.Pick("+ Insert into Active Cell", "+ လက်ရှိအကွက်ထဲထည့်"),
                Color.FromArgb(232, 246, 237),
                Color.FromArgb(16, 102, 52),
                Color.FromArgb(182, 222, 196),
                _fontBrandStats);
            btnInsertWords.Click += (s, e) =>
            {
                var conv = MyanmarNumberToWordsConverter.Convert(txtNum.Text, _numberMode);
                if (conv.Success)
                {
                    RequestInsertTextIntoCell?.Invoke(conv.BurmeseWords);
                }
            };
            actFlow.Controls.Add(btnCopyWords);
            actFlow.Controls.Add(btnInsertWords);
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(actFlow, 0, r++);

            return card;
        }

        private Control BuildMyanmarCalendarCard(int cardWidth, int innerWrap)
        {
            var card = CreateStyledCardContainer(cardWidth, Color.FromArgb(196, 118, 12));
            int r = 0;

            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(new Label
            {
                Text = UiLocalizer.Pick(
                    "§ Myanmar Traditional & Official Date Calendar (Offline)",
                    "§ မြန်မာသက္ကရာဇ် နှင့် ရုံးစာ ရက်စွဲပြက္ခဒိန် (Offline)"),
                Font = _fontBodyBold,
                ForeColor = Color.FromArgb(148, 86, 8),
                AutoSize = true,
                MaximumSize = new Size(innerWrap, 0),
                Tag = WrapTag,
                Margin = new Padding(0, 0, 0, 5)
            }, 0, r++);

            var dtPicker = new DateTimePicker
            {
                Format = DateTimePickerFormat.Long,
                Value = _selectedCalendarDate,
                Dock = DockStyle.Top,
                Margin = new Padding(0, 0, 0, 5)
            };

            var lblCalOut = new Label
            {
                Font = _fontSmallBold,
                ForeColor = Color.FromArgb(44, 54, 70),
                BackColor = Color.FromArgb(255, 249, 235),
                AutoSize = true,
                MaximumSize = new Size(innerWrap, 0),
                Tag = WrapTag,
                Dock = DockStyle.Fill,
                Padding = new Padding(8, 6, 8, 6),
                Margin = new Padding(0, 0, 0, 5)
            };

            void UpdateDateText()
            {
                _selectedCalendarDate = dtPicker.Value.Date;
                MyanmarDateInfo info = MyanmarTraditionalCalendar.FromGregorian(_selectedCalendarDate);
                lblCalOut.Text = $"{info.OfficialGregorianDateText}\n({info.OfficialMyanmarDateText} • {info.WeekdayBurmese}နေ့)";
            }

            dtPicker.ValueChanged += (s, e) => UpdateDateText();
            UpdateDateText();

            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(dtPicker, 0, r++);
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(lblCalOut, 0, r++);

            var dateBtnFlow = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink
            };

            var btnInsertDual = CreatePillButton(
                UiLocalizer.Pick("+ Insert Official Date", "+ ရုံးသုံးရက်စွဲ အကွက်ထဲထည့်"),
                Color.FromArgb(232, 246, 237),
                Color.FromArgb(16, 102, 52),
                Color.FromArgb(182, 222, 196),
                _fontBrandStats);
            btnInsertDual.Click += (s, e) =>
            {
                MyanmarDateInfo info = MyanmarTraditionalCalendar.FromGregorian(dtPicker.Value.Date);
                RequestInsertTextIntoCell?.Invoke($"{info.OfficialGregorianDateText} ({info.OfficialMyanmarDateText})");
            };

            var btnCopyDate = CreatePillButton(
                UiLocalizer.Pick("Copy Date", "ရက်စွဲ ကူးယူ (Copy)"),
                Color.FromArgb(242, 245, 250),
                Color.FromArgb(44, 56, 74),
                Color.FromArgb(212, 220, 232),
                _fontBrandStats);
            btnCopyDate.Click += (s, e) =>
            {
                MyanmarDateInfo info = MyanmarTraditionalCalendar.FromGregorian(dtPicker.Value.Date);
                try
                {
                    Clipboard.SetText($"{info.OfficialGregorianDateText} ({info.OfficialMyanmarDateText})");
                    ShowToastBanner(UiLocalizer.Pick(
                        "✓ Copied official dual date to clipboard.",
                        "✓ ရုံးသုံးရက်စွဲကို ကူးယူပြီးပါပြီ။"));
                }
                catch { }
            };

            dateBtnFlow.Controls.Add(btnInsertDual);
            dateBtnFlow.Controls.Add(btnCopyDate);
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(dateBtnFlow, 0, r++);

            return card;
        }
    }
}

