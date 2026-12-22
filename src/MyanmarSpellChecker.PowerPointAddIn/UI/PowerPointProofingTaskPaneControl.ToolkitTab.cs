// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Htet Yar Zar (ထက်ရာဇာ)
// M.Sc. Part II Candidate in Geology (M.Sc. Part I Completed), Department of Geology, Kyaukse University
// Kyaukse, Mandalay Region, Myanmar. Preserving author attribution is mandatory under GPLv3 Section 7(b) (see NOTICE).

using System;
using System.Drawing;
using System.Windows.Forms;
using MyanmarSpellChecker.Core.Localization;
using MyanmarSpellChecker.Core.Official;

namespace MyanmarSpellChecker.PowerPointAddIn.UI
{
    public sealed partial class PowerPointProofingTaskPaneControl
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

            // 1. Presentation Quality Scorecard Card
            _cardsPanel.Controls.Add(BuildQualityScoreCard(cardWidth, innerWrap));

            // 2. Slide Font Unifier & Legacy Converter Card (Design-Safe + 30-Step Undo)
            _cardsPanel.Controls.Add(BuildSlideBatchToolkitCard(cardWidth, innerWrap));

            // 2A. Screen Wavy Underlines — Show / Hide (Session) Card
            _cardsPanel.Controls.Add(BuildPptWavyUnderlinesCard(cardWidth, innerWrap));

            // 3. Slide Title & Bullet Smart-ZWSP Line-Wrap Studio Card
            _cardsPanel.Controls.Add(BuildPowerPointZwspStudioCard(cardWidth, innerWrap));

            // 4. Kyat Lakh Financial Slide Helper Card
            _cardsPanel.Controls.Add(BuildKyatLakhConverterCard(cardWidth, innerWrap));

            // 5. Myanmar Traditional & Official Date Calendar Card
            _cardsPanel.Controls.Add(BuildMyanmarCalendarCard(cardWidth, innerWrap));

            _cardsPanel.ResumeLayout(true);
        }

        private Control BuildQualityScoreCard(int cardWidth, int innerWrap)
        {
            DocumentQualityReport rep = _latestQualityReport ?? new DocumentQualityReport();
            Color stripe = rep.OverallScore >= 90
                ? Color.FromArgb(16, 124, 65)
                : (rep.OverallScore >= 75 ? Color.FromArgb(183, 71, 42) : Color.FromArgb(217, 138, 18));

            var card = CreateStyledCardContainer(cardWidth, stripe);
            int r = 0;

            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(new Label
            {
                Text = UiLocalizer.Pick(
                    $"★ Presentation Quality Score — {rep.OverallScore}% ({rep.LocalizedGradeLabel})",
                    $"★ PowerPoint မြန်မာစာ အရည်အသွေး — {rep.OverallScore}% ({rep.LocalizedGradeLabel})"),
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
                Color.FromArgb(183, 71, 42),
                Color.White,
                Color.FromArgb(150, 54, 30),
                _fontBrandStats);
            btnExport.Click += (s, e) => RequestExportAuditWorkbook?.Invoke();

            btnRow.Controls.Add(btnRefresh, 0, 0);
            btnRow.Controls.Add(btnExport, 1, 0);
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(btnRow, 0, r++);

            return card;
        }

        private Control BuildPptWavyUnderlinesCard(int cardWidth, int innerWrap)
        {
            Color accent = _isVisualUnderlineEnabled ? Color.FromArgb(183, 71, 42) : Color.FromArgb(180, 114, 8);
            var card = CreateStyledCardContainer(cardWidth, accent);
            int r = 0;

            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(new Label
            {
                Text = UiLocalizer.Pick(
                    "✦ Screen Wavy Underlines — Show / Hide (Session)",
                    "✦ ဖန်သားပြင် မျဉ်းလှိုင်းများ ပြ/ဖျောက် (ယခုအကြိမ်)"),
                Font = _fontBodyBold,
                ForeColor = Color.FromArgb(150, 52, 26),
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
                        "● Status: SHOWN (screen-only overlay — slide design & saved .pptx files are never modified)",
                        "● အခြေအနေ — ပြသထားသည် (.pptx ဖိုင်နှင့် ဆလိုက်ဒီဇိုင်းကို လုံးဝ မပြောင်းလဲပါ)")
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
                _isVisualUnderlineEnabled ? Color.FromArgb(253, 242, 238) : Color.FromArgb(183, 71, 42),
                _isVisualUnderlineEnabled ? Color.FromArgb(165, 52, 24) : Color.White,
                _isVisualUnderlineEnabled ? Color.FromArgb(236, 198, 184) : Color.FromArgb(154, 58, 32),
                _fontSmallBold);
            btnToggle.Click += (s, e) => RequestToggleVisualUnderlines?.Invoke(!_isVisualUnderlineEnabled);
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(btnToggle, 0, r++);
            return card;
        }

        private Control BuildSlideBatchToolkitCard(int cardWidth, int innerWrap)
        {
            var card = CreateStyledCardContainer(cardWidth, Color.FromArgb(183, 71, 42));
            int r = 0;

            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(new Label
            {
                Text = UiLocalizer.Pick(
                    "⚙ Slide Font Unifier & Text Converters (Design-Safe + Undo)",
                    "⚙ ဆလိုက်ဖောင့်နှင့် စာသားပြောင်းလဲရေး ကိရိယာများ (Design-Safe + Undo)"),
                Font = _fontBodyBold,
                ForeColor = Color.FromArgb(150, 52, 26),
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
                BackColor = Color.FromArgb(250, 241, 238),
                Padding = new Padding(2),
                Margin = new Padding(0, 0, 0, 6)
            };
            scopeToggle.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52F));
            scopeToggle.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48F));
            scopeToggle.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var btnFullDeck = CreateTabSegmentButton(UiLocalizer.Pick("Entire Presentation", "ဆလိုက်တွဲ တစ်ခုလုံး"));
            var btnSelOnly = CreateTabSegmentButton(UiLocalizer.Pick("Selection Only", "ရွေးထားသည့်ပုံသာ"));
            StyleSegment(btnFullDeck, !_toolkitSelectionOnly, Color.FromArgb(183, 71, 42));
            StyleSegment(btnSelOnly, _toolkitSelectionOnly, Color.FromArgb(183, 71, 42));

            btnFullDeck.Click += (s, e) =>
            {
                _toolkitSelectionOnly = false;
                RenderToolkitWorkspace();
            };
            btnSelOnly.Click += (s, e) =>
            {
                _toolkitSelectionOnly = true;
                RenderToolkitWorkspace();
            };
            scopeToggle.Controls.Add(btnFullDeck, 0, 0);
            scopeToggle.Controls.Add(btnSelOnly, 1, 0);
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(scopeToggle, 0, r++);

            var btnFont = CreateActionButton(
                "WinInnwa / Zawgyi  ➔  Pyidaungsu Unicode",
                Color.FromArgb(253, 242, 238),
                Color.FromArgb(165, 52, 24),
                Color.FromArgb(236, 198, 184),
                _fontSmallBold);
            btnFont.Margin = new Padding(0, 0, 0, 5);
            btnFont.Click += (s, e) => RequestConvertLegacyFonts?.Invoke(_toolkitSelectionOnly);
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(btnFont, 0, r++);

            var btnUnifyPyidaungsu = CreateActionButton(
                UiLocalizer.Pick(
                    "★ Unify All Myanmar Slide Runs  ➔  Pyidaungsu Font",
                    "★ မြန်မာစာသားအားလုံး Pyidaungsu ဖောင့် တစ်ပြေးညီညှိမည်"),
                Color.FromArgb(238, 244, 255),
                Color.FromArgb(18, 68, 148),
                Color.FromArgb(188, 210, 245),
                _fontSmallBold);
            btnUnifyPyidaungsu.Margin = new Padding(0, 0, 0, 5);
            btnUnifyPyidaungsu.Click += (s, e) => RequestUnifyMyanmarFonts?.Invoke(_toolkitSelectionOnly);
            _toolTip.SetToolTip(
                btnUnifyPyidaungsu,
                UiLocalizer.Pick(
                    "Standardizes Myanmar script runs across Slide TextBoxes, Tables, Groups & Notes to Pyidaungsu while keeping English brand fonts, bold, font sizes, and RGB colors intact",
                    "အင်္ဂလိပ်ဖောင့်၊ အရောင်၊ စာလုံးအရွယ်အစားနှင့် Bold များကို မထိခိုက်စေဘဲ မြန်မာစာသားများကိုသာ Pyidaungsu ဖောင့်သို့ တစ်ပြေးညီ ပြောင်းလဲပေးသည်"));
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(btnUnifyPyidaungsu, 0, r++);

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
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(btnRepairPdf, 0, r++);

            var btnPasteClean = CreateActionButton(
                UiLocalizer.Pick(
                    "❖ Paste Clean from Clipboard (PDF / Zawgyi)",
                    "❖ Clipboard မှ သန့်စင်ပြီး ဆလိုက်ထဲ ကူးထည့်မည်"),
                Color.FromArgb(234, 247, 245),
                Color.FromArgb(12, 96, 88),
                Color.FromArgb(172, 222, 214),
                _fontSmallBold);
            btnPasteClean.Margin = new Padding(0, 0, 0, 5);
            btnPasteClean.Click += (s, e) => RequestPasteCleanClipboard?.Invoke();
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
            numGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            numGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            numGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var btnToMm = CreateActionButton(
                UiLocalizer.Pick("0-9 ➔ ၀-၉ (Slides)", "0-9 ➔ ၀-၉ (ဆလိုက်)"),
                Color.FromArgb(244, 247, 252),
                Color.FromArgb(34, 48, 68),
                Color.FromArgb(210, 218, 232),
                _fontBrandStats);
            btnToMm.Margin = new Padding(0, 0, 3, 0);
            btnToMm.Click += (s, e) => RequestFormatNumerals?.Invoke(true, _toolkitSelectionOnly);

            var btnToAscii = CreateActionButton(
                UiLocalizer.Pick("၀-၉ ➔ 0-9 (Slides)", "၀-၉ ➔ 0-9 (ဆလိုက်)"),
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
                    "Standardize Slide Punctuation (၊ / ။) & Spacing",
                    "ဆလိုက် ပုဒ်ဖြတ်ပုဒ်ရပ် (၊ / ။) နှင့် အကွာအဝေး စံညှိမည်"),
                Color.FromArgb(246, 248, 252),
                Color.FromArgb(46, 58, 76),
                Color.FromArgb(212, 220, 232),
                _fontBrandStats);
            btnPunct.Click += (s, e) => RequestFormatPunctuation?.Invoke(_toolkitSelectionOnly);
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(btnPunct, 0, r++);

            return card;
        }

        private Control BuildPowerPointZwspStudioCard(int cardWidth, int innerWrap)
        {
            var card = CreateStyledCardContainer(cardWidth, Color.FromArgb(24, 90, 188));
            int r = 0;

            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(new Label
            {
                Text = UiLocalizer.Pick(
                    "✦ Slide Title & Bullet Smart-ZWSP Line-Wrap Studio",
                    "✦ ဆလိုက်ခေါင်းစဉ်နှင့် Bullet စာကြောင်းဆင်း Smart-ZWSP စနစ်"),
                Font = _fontBodyBold,
                ForeColor = Color.FromArgb(18, 58, 128),
                AutoSize = true,
                MaximumSize = new Size(innerWrap, 0),
                Tag = WrapTag,
                Margin = new Padding(0, 0, 0, 4)
            }, 0, r++);

            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(new Label
            {
                Text = UiLocalizer.Pick(
                    "Prevents ugly mid-word line breaks inside large Burmese slide titles, narrow columns, and bullet points by placing invisible U+200B break opportunities strictly at lexical word boundaries.",
                    "PowerPoint ခေါင်းစဉ်ကြီးများနှင့် Bullet စာသားဘောင်များတွင် မြန်မာစာလုံးအလယ်မှ အရုပ်ဆိုးစွာ စာကြောင်းပြတ်ကျခြင်း မဖြစ်စေရန် ပုဒ်စပ်နေရာများ၌သာ Smart-ZWSP ထည့်သွင်းပေးသည်။"),
                Font = _fontSmall,
                ForeColor = Color.FromArgb(52, 64, 82),
                BackColor = Color.FromArgb(240, 246, 255),
                AutoSize = true,
                MaximumSize = new Size(innerWrap, 0),
                Tag = WrapTag,
                Dock = DockStyle.Fill,
                Padding = new Padding(6, 5, 6, 5),
                Margin = new Padding(0, 0, 0, 6)
            }, 0, r++);

            var btnInjectZwsp = CreateActionButton(
                UiLocalizer.Pick(
                    "✦ Apply Smart Word-Boundary Line-Wrap (ZWSP)",
                    "✦ စာလုံးမပြတ်စေသော Smart-ZWSP ထည့်သွင်းမည်"),
                Color.FromArgb(24, 90, 188),
                Color.White,
                Color.FromArgb(18, 72, 158),
                _fontSmallBold);
            btnInjectZwsp.Margin = new Padding(0, 0, 0, 5);
            btnInjectZwsp.Click += (s, e) => RequestInjectSmartSlideZwsp?.Invoke(_toolkitSelectionOnly);
            card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            card.Controls.Add(btnInjectZwsp, 0, r++);

            var btnStripZwsp = CreateActionButton(
                UiLocalizer.Pick(
                    "Strip All Hidden ZWSP Characters",
                    "မမြင်ရသော ZWSP အားလုံး ပြန်ဖယ်ရှားမည်"),
                Color.FromArgb(244, 247, 252),
                Color.FromArgb(46, 58, 76),
                Color.FromArgb(210, 218, 232),
                _fontBrandStats);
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
                    "Ks Kyat Lakh / Million Presentation Words Converter",
                    "Ks ကျပ်ငွေ (သိန်း/သန်း) ဆလိုက်စာသား ပြောင်းစက်"),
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

            var btnReadSel = CreateActionButton(
                UiLocalizer.Pick("⚡ Read Slide", "⚡ ဆလိုက်မှဖတ်"),
                Color.FromArgb(238, 245, 255),
                Color.FromArgb(20, 74, 158),
                Color.FromArgb(192, 212, 245),
                _fontBrandStats);
            btnReadSel.Click += (s, e) =>
            {
                string slideNum = RequestGetSelectedNumericText?.Invoke() ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(slideNum))
                {
                    txtNum.Text = slideNum;
                }
                else
                {
                    ShowToastBanner(UiLocalizer.Pick(
                        "⚠ Select a number or text box containing digits on a slide first.",
                        "⚠ ကျေးဇူးပြု၍ ဆလိုက်ပေါ်ရှိ ကိန်းဂဏန်းပါသော စာသားကို အရင်ရွေးချယ်ပါ။"), isSuccess: false);
                }
            };

            inputRow.Controls.Add(txtNum, 0, 0);
            inputRow.Controls.Add(btnReadSel, 1, 0);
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
                UiLocalizer.Pick("+ Insert into Slide", "+ ဆလိုက်ထဲထည့်"),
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
                UiLocalizer.Pick("+ Insert Official Date", "+ ရုံးသုံးရက်စွဲ ဆလိုက်ထဲထည့်"),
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
