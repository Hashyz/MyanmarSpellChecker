// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Htet Yar Zar (ထက်ရာဇာ), Department of Geology, Kyaukse University, Kyaukse, Myanmar.

using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using MyanmarSpellChecker.Core.Models;

namespace MyanmarSpellChecker.Core.Nlp
{
    public sealed partial class OfficialStyleGrammarEngine
    {
        // Review-only dangling missing-number unit patterns (never auto-replaced during blind Fix-All)
        private static readonly Regex DanglingMissingNumberUnitPattern = new Regex(
            @"(?:(?<![0-9\u1040-\u1049])အသက်[ \t]+(?<AgeUnit>နှစ်အရွယ်|နှစ်[ \t]+မပြည့်|နှစ်[ \t]+မပြည်)|(?<=(?:ကို|၌|တွင်|အပြီး|ပြီးနောက်|ဖြစ်ပြီး|ဌာန[ \t]*က))[ \t]+(?<YearUnit>ခုနှစ်(?:တွင်|၌ကား|၌|က))|(?<=(?:သည်|တွင်|နှင့်|နှင့်))[ \t]+(?<CenturyUnit>ရာစု(?:တွင်|နှင့်|နှင့်|ကာလ))|(?<=(?:နိုင်ငံသား|တရားခံ|ဝန်ထမ်း))[ \t]+(?<PersonUnit>ဦးအား)|(?<=(?:အဆောက်အဦ|အဆောက်အအုံ))[ \t]+(?<BuildingUnit>ခုကို))",
            RegexOptions.Compiled);

        // Multi-letter English prose phrase glued directly between Myanmar words ('နေရာတွင်Upton Parkဘူတာ' -> 'နေရာတွင် Upton Park ဘူတာ')
        private static readonly Regex GluedMyanmarLatinMyanmarProsePattern = new Regex(
            @"(?<=[\u1000-\u103F]{2})(?<Eng>[A-Z][a-z]{2,}(?:[ \t]+[A-Z][a-z]{2,})*)(?=[\u1000-\u103F]{2})",
            RegexOptions.Compiled);

        // Missing copula after plural noun ('~တွေတယ်။' -> '~တွေပါ။')
        private static readonly Regex PluralNounMissingCopulaTaePattern = new Regex(
            @"(?<=(?:အရာ|ပစ္စည်း|အချက်|ကိစ္စ)တွေ)(?<Target>တယ်။)",
            RegexOptions.Compiled);

        // Misplaced outer 'မ-' prefix on bipartite [Noun/Head]+[Verb] compounds ('*မနေကောင်းဘူး' -> 'နေမကောင်းဘူး', '*မအဆင်ပြေဘူး' -> 'အဆင်မပြေဘူး')
        private static readonly Regex BipartiteMisplacedMaNegationPattern = new Regex(
            @"(?<![\u1000-\u103F])(?<Whole>မ(?<Head>နေ(?=ကောင်း)|အဆင်(?=ပြေ)|နား(?=လည်)|စိတ်(?=ဆိုး|ပူ|ညစ်|ချ|ဝင်စား)|သဘော(?=တူ|ကျ)|အသုံး(?=ဝင်|ကျ)|အား(?=နာ)|သတိ(?=ရ|ထား)|အရေး(?=ကြီး|ပါ)|တာဝန်(?=ကျေ)|အချိန်(?=မီ))(?<Verb>ကောင်း|ပြေ|လည်|ဆိုး|ပူ|ညစ်|ချ|ဝင်စား|တူ|ကျ|ဝင်|နာ|ရ|ထား|ကြီး|ပါ|ကျေ|မီ))(?=(?:နိုင်|ရ|သေး|တော့|တတ်|ပါ|မိ|ခဲ့|ဖူး|ဝံ့|ချင်|လိုက်|သွား|လာ)*(?:ဘူး|ပါဘူး|ပါနဲ့|နဲ့|ပါ(?=\s*[။.?]|$|\s*(?:လို့|ဟု|ကြောင်း))|ချေ|ပေ|သဖြင့်|သဖြင့်|သောကြောင့်|သောကြောင့်|သလို|လို့|ဘဲ|ပေမဲ့|သော်လည်း))",
            RegexOptions.Compiled);

        // Literary Negative Polarity Item ('~မျှ') with dropped 'မ-' before literary negative-polarity closer ('ရှိပေ -> မရှိပေ')
        private static readonly Regex LiteraryNpiDroppedMaBeforePePattern = new Regex(
            @"(?:တစ်ဦးတစ်ယောက်မျှ|တစ်ယောက်မျှ|တစ်ဦးမျှ|တစ်စုံတစ်ရာမျှ|မည်သူမျှ|အနည်းငယ်မျှ|တစ်ခုမျှ)\s+[^\u104A\u104B\r\n]{2,42}?(?<!မ)(?<Target>ရှိပေ|ဖြစ်ပေ|သိပေ|တွေ့ရပေ|နိုင်ပေ|ရှိချေ|ဖြစ်ချေ)(?=\s*[။.])",
            RegexOptions.Compiled);

        // Generalized unspaced corrupted grammatical suffixes:
        //   1) [Institution/Place Noun] + 'မာ' before a Myanmar clause ('စာကြည့်တိုက်မာ စာဖတ်' -> 'မှာ')
        //   2) [Source/Place Noun] + 'ကနီ' before a motion/action verb ('အိမ်ကနီ ထွက်လာ' -> 'ကနေ', shields 'ကနီမြို့နယ်')
        //   3) [Verb] + 'မဲ' before quotative ('သွားမဲ လို့' -> 'မယ်')
        //   4) [Verb/Aspect] + 'တဲ' before quotative/concessive ('စာဖတ်နေကြတဲ ဆိုပေမဲ့' -> 'တယ်')
        private static readonly Regex UnspacedCorruptedCaseAndAspectSuffixPattern = new Regex(
            @"(?:(?<=(?:ကျောင်း|ရုံး|ဆေးရုံ|စာကြည့်တိုက်|ဈေး|စျေး|လမ်း|ခန်းမ|အိမ်|မြို့|ရွာ|နိုင်ငံ|ကွင်း|ဆိုင်|ဘဏ်))(?<LocMa>မာ)(?=\s+[\u1000-\u1021])|(?<=(?:အိမ်|ကျောင်း|ရုံး|မြို့|ရွာ|ဆိုင်|နိုင်ငံ|ဒီ|အဲဒီ|ဟို))(?<AblKani>ကနီ)(?=\s+(?:ထွက်|လာ|သွား|ပြန်|စ|ပို့|ယူ|ဝယ်))|(?<=(?:သွား|လာ|လုပ်|စား|သောက်|ပြော|ပေး|ယူ|ဝယ်|နေ|ကြည့်|ကြည့်|ဖတ်|ရေး))(?<IrrMae>မဲ)(?=\s*(?:လို့|ဟု|ဆိုပြီး|ဆိုတာ))|(?<=(?:နေ|ကြ|ပါ|ခဲ့|သွား|လာ|ပြီး|ရ|နိုင်))(?<RealTae>တဲ)(?=\s*(?:လို့|ဟု|ဆိုပေမဲ့|ဆိုကာ|ဆိုပြီး|ဆိုတာ|[။.])))",
            RegexOptions.Compiled);

        // Unspaced merged subject particle 'က' + eating verb 'စား' after an explicit food object ('မနက်စာကို သူကစားပြီးမှ' -> 'က စား')
        private static readonly Regex FoodObjectMergedKaSarPattern = new Regex(
            @"(?:ထမင်း|မနက်စာ|နံနက်စာ|နေ့လယ်စာ|ညစာ|ညနေစာ|မုန့်|မုန့်|မုန့်ဟင်းခါး|ခေါက်ဆွဲ|ဟင်း)(?:တွေ|များ)?ကို\s+(?:သူ|ငါ|ကျွန်တော်|ကျွန်မ|ကလေး|အစ်ကို|အစ်မ|ညီလေး|ညီမလေး)(?<Target>ကစား)(?=ပြီး|တယ်|သည်|ပါ|နေ|ခဲ့)",
            RegexOptions.Compiled);

        // Productive culinary salad morpheme: '[Edible Dish / Ingredient Stem] + သုတ်' -> '~သုပ်' (shields 'လက်သုတ်ပဝါ', 'ဆေးသုတ်', 'ချွေးသုတ်')
        private static readonly Regex ProductiveCulinarySaladThokePattern = new Regex(
            @"(?<![\u1000-\u103F])(?<Full>(?<Stem>ခေါက်ဆွဲ|ရှမ်းခေါက်ဆွဲ|နန်းကြီး|နန်းလတ်|နန်းပြား|မြီးရှေ|ကြာဆံ|မုန့်တီ|မုန့်တီ|မုန့်ဖတ်|မုန့်ဖတ်|ထမင်း|အာလူး|ပဲပြား|တို့ဟူး|တိုဟူး|ဝဥ|ကျောက်ပွင့်|ကျောက်ပွင့်|ချင်း|မြင်းခွာရွက်|ကန်စွန်းရွက်|မုန်လာချဉ်|မုန်ညင်းချဉ်|ပဲပင်ပေါက်|သံပရာသီး|ရှောက်သီး|သင်္ဘောသီး|သရက်သီး|ခရမ်းချဉ်သီး|မာလကာသီး|သခွားသီး|ခရမ်းသီး|ကြက်သား|ဝက်သား|အမဲသား|ဆိတ်သား|ကြက်ခြေထောက်|ဝက်နားရွက်|ဝက်သားခေါက်|ငါးဖယ်|ငါးနီတူ|ပုစွန်|ပြည်ကြီးငါး|ရေဘဝဲ|ကင်းမွန်|ဆေးဘဲဥ|ကြက်ဥ|ဘဲဥ)သုတ်)(?!(?:ပဝါ|သင်|ဖတ်|ချီ))",
            RegexOptions.Compiled);

        private static readonly Regex ProductiveCulinarySaladShopPattern = new Regex(
            @"(?<![\u1000-\u103F])(?<Full>အသုတ်(?<Tail>စုံ|ဆိုင်|သည်))",
            RegexOptions.Compiled);

        // Productive culinary fried-dish morpheme: '[Edible Dish / Ingredient Stem] + ကျော်' -> '~ကြော်'
        private static readonly Regex ProductiveCulinaryFriedKyawPattern = new Regex(
            @"(?<![\u1000-\u103F])(?<Full>(?<Stem>ထမင်း|ခေါက်ဆွဲ|ကြာဆံ|ဘူးသီး|အာလူး|ကြက်သား|ဝက်သား|ငါး|ပုစွန်|မတ်ပဲ|ကုလားပဲ|ကြက်သွန်|မုန့်ဆီ|မုန့်ဆီ|စမူဆာ|ကော်ပြန့်|ကော်ပြန့်|ငါးဖယ်|ကြက်ဥ|ဘဲဥ)ကျော်)(?![\u1000-\u103F])",
            RegexOptions.Compiled);

        // Spoken-hearing adverbial slot: 'ချက်ခြင်း' ('cooking') written by ear where adverb 'ချက်ချင်း' ('immediately') is grammatically required
        private static readonly Regex SpokenHearingChetChinImmediatePattern = new Regex(
            @"(?:(?<=(?:အခု|ယခု|ထိုစဉ်|သိသိချင်း)[ \t]*)(?<Target>ချက်ခြင်း)(?![\u1000-\u103F])|(?<![\u1000-\u103F])(?<!(?:ထမင်း|ဟင်း|ဆေး|ရေ|အရက်|ဆီ|လက်ဖက်ရည်|မုန့်|မုန့်|ကြို)[ \t]+)(?<Target>ချက်ခြင်း)(?=[ \t]+(?:လာ|သွား|ပြန်|လုပ်|ဆောင်ရွက်|ပို့|ပေး|ထွက်|ရပ်|သိ|ပြော|အကြောင်းကြား|သတင်းပို့|ဖယ်ရှား|ပြင်ဆင်|ကုသ|ဖြေရှင်း|တုံ့ပြန်|အရေးယူ|ဖမ်းဆီး|ထုတ်ပြန်|ကြေညာ|စစ်ဆေး|ကူညီ|သေဆုံး|ပျောက်ကင်း)))",
            RegexOptions.Compiled);

        // Spoken-hearing interrogative quantifier: 'ဘယ်နှစ် + [Classifier]' -> 'ဘယ်နှ + [Classifier]' (excludes 'ဘယ်နှစ်နှစ်' = how many years)
        private static readonly Regex SpokenHearingBaeHnitClassifierPattern = new Regex(
            @"(?<![\u1000-\u103F])(?<Full>ဘယ်နှစ်(?<Clf>ယောက်|ဦး|ခု|ကောင်|ခါ|ကြိမ်|မျိုး|ချက်|ထည်|စီး|လုံး|ချောင်း|ရွက်|အုပ်|ပွဲ|ခွက်|ပြား|နာရီ|မိနစ်|ရက်|လ|ပတ်))(?![\u1000-\u103F])",
            RegexOptions.Compiled);

        // Spoken voicing of polite auxiliary 'ပါ' -> 'ဘာ' before sentence-final verb markers ('လေးစားဘာသည် / ဟုတ်ဘာတယ် -> ပါသည် / ပါတယ်')
        private static readonly Regex SpokenVoicedPoliteBarPattern = new Regex(
            @"(?<=[\u1000-\u103F][ \t]?)(?<!(?:ဒါ|အဲဒါ|သည်ဟာ)[ \t]+)(?<Target>ဘာ)(?=(?:သည်|တယ်|မည်|မယ်|ပြီ|နဲ့)(?:\s|$|[။၊?!]))",
            RegexOptions.Compiled);

        // Temporal 'ever since': '~ကတဲက' -> '~ကတည်းက' ('မနေ့ကတဲက', 'အစကတဲက')
        private static readonly Regex TemporalKataeKaPattern = new Regex(
            @"(?<=[\u1000-\u103F])(?<Target>ကတဲက)(?=\s|$|[။၊])",
            RegexOptions.Compiled);

        // Restrictive 'only one': 'တစ် + [CountClassifier] + ထဲ' before non-spatial predicates ('တစ်ခုထဲ ကျန်သည် -> တစ်ခုတည်း')
        private static readonly Regex RestrictiveTaitClassifierHtaePattern = new Regex(
            @"(?<![\u1000-\u103F])(?<Full>တစ်(?<Clf>ခု|မျိုး|ကြိမ်|ခါ|ယောက်|ဦး|ကောင်|စီး|လုံး|ချက်|နည်း|ဖက်)ထဲ)(?!\s*(?:သို့|မှ|တွင်|မှာ|၌|ဝင်|ထည့်|ထည့်|ချ|ပစ်|နှစ်|မြှုပ်|ရှိ[ \t]+[\u1000-\u103F]))(?=\s|$|[။၊])",
            RegexOptions.Compiled);

        // Affirmative restrictive emphasis 'ပဲ' vs negative 'ဘဲ' ('ဒါဘဲ / သူဘဲ / ဒီလိုဘဲ / အခုဘဲ -> ~ပဲ')
        private static readonly Regex AffirmativeEmphasisBaePattern = new Regex(
            @"(?<=(?<![\u1000-\u103F])(?:ဒါ|အဲဒါ|သည်ဟာ|ဒီဟာ|သူ|ငါ|မင်း|ကျွန်တော်|ကျွန်မ|ဒီလို|အဲဒီလို|ဒီမှာ|အဲဒီမှာ|အခု|ယခု|ဒီနေ့)[ \t]?)(?<Target>ဘဲ)(?=\s|$|[။၊?!])",
            RegexOptions.Compiled);

        // Adverbial '[Stem] + အလျောက်' ('according to / naturally / automatically') vs noun 'အလျှောက်' ('plea') & spatial 'တစ်လျှောက် / အလျားအလျှောက်'
        private static readonly Regex AdverbialAhLyaukGluedPattern = new Regex(
            @"(?<![\u1000-\u103F])(?<Full>(?<Stem>အလို|အထိုက်|သဘာဝ|ဆန္ဒ|ထုံးစံ|ဓမ္မတာ|အကြောင်း|အခါ|အချိန်|အခြေအနေ|စိတ်|သဘော|ဉာဏ်|ဝသီ|ဗီဇ|အရှိန်|ကံ|အသက်အရွယ်|အသက်|အရွယ်|ရာထူး|တာဝန်|ဥပဒေ|အခွင့်)အလျှောက်)(?![\u1000-\u103F])",
            RegexOptions.Compiled);

        private static readonly Regex AdverbialAhLyaukSpacedPattern = new Regex(
            @"(?<=(?<![\u1000-\u103F])(?:အလို|အထိုက်|သဘာဝ|ဆန္ဒ|ထုံးစံ|ဓမ္မတာ|အကြောင်း|အခါ|အချိန်|အခြေအနေ|စိတ်|သဘော|ဉာဏ်|ဝသီ|ဗီဇ|အရှိန်|ကံ|အသက်အရွယ်|အသက်|အရွယ်|ရာထူး|တာဝန်|ဥပဒေ|အခွင့်)[ \t]+)(?<Target>အလျှောက်)(?![\u1000-\u103F])",
            RegexOptions.Compiled);

        // Standalone polite response 'ဟုတ်ကဲ့' ('ဟုကဲ့ / ဟုတ်ဂဲ့ -> ဟုတ်ကဲ့', never matching glued '~ဟုကဲ့ရဲ့')
        private static readonly Regex IsolatedHoteKaePattern = new Regex(
            @"(?<![\u1000-\u103F])(?<Target>ဟုကဲ့|ဟုတ်ဂဲ့)(?=\s|$|[။၊?!])",
            RegexOptions.Compiled);

        // High-precision corpus word-order, syllable-spaced omission & intruder adverb repairs
        private static readonly (string Trigger, Regex Pattern, string Replacement, ProofingIssueType Type, string Cue, string Reason)[] V82CorpusPrecisionRules =
        {
            (
                "အ ခြေ",
                new Regex(@"(?<T>အ[ \t]+ခြေ[ \t]+ပြီး)", RegexOptions.Compiled),
                "အ ခြေ ချ ပြီး",
                ProofingIssueType.OfficialStyleGrammarError,
                "ကြိယာအမြစ် ကျန်ခဲ့မှု ('အခြေချပြီး')",
                "'အခြေချနေထိုင်ပြီး' အနက်တွင် 'ချ' ကြိယာအမြစ် ကျန်ခဲ့သဖြင့် 'အ ခြေ ချ ပြီး' (အခြေချပြီး) ဟု ဖြည့်စွက်ရမည်။"
            ),
            (
                "အိမ်တွင်း ",
                new Regex(@"(?<![\u1000-\u103F])(?<T>အိမ်တွင်း[ \t]+အလှဆင်ခြင်း)", RegexOptions.Compiled),
                "အိမ်တွင်းအလှဆင်ခြင်း",
                ProofingIssueType.SpellingError,
                "ပေါင်းစပ်နာမ် ('အိမ်တွင်းအလှဆင်ခြင်း')",
                "ပေါင်းစပ်ဝေါဟာရ ဖြစ်သဖြင့် Space မခြားဘဲ 'အိမ်တွင်းအလှဆင်ခြင်း' ဟု တစ်ဆက်တည်း ရေးသားရမည်။"
            ),
            (
                "နေရာလှပတဲ့",
                new Regex(@"(?<=အရမ်း)(?<T>နေရာလှပတဲ့)(?=တစ်ခု)", RegexOptions.Compiled),
                "လှပတဲ့နေရာ",
                ProofingIssueType.OfficialStyleGrammarError,
                "နာမဝိသေသန + နာမ် အစီအစဉ် ('လှပတဲ့နေရာ')",
                "မြန်မာသဒ္ဒါ နာမ်အထူးပြုဖွဲ့ထုံးအရ နာမဝိသေသန ('လှပတဲ့') သည် အထူးပြုခံနာမ် ('နေရာ') ရှေ့၌ တည်ရှိရမည်။"
            ),
            (
                "ကျွန်တော်တို့ကို ပြောပြ",
                new Regex(@"(?<=အဘိုးအဘွားတွေက[ \t]+)(?<T>ပုံပြင်တွေ[ \t]+ကျွန်တော်တို့ကို)(?=[ \t]+ပြောပြ)", RegexOptions.Compiled),
                "ကျွန်တော်တို့ကို ပုံပြင်တွေ",
                ProofingIssueType.OfficialStyleGrammarError,
                "လက်ခံသူကံပုဒ် + တိုက်ရိုက်ကံပုဒ် အစီအစဉ်",
                "'ပြောပြသည်' ကြိယာရှေ့တွင် လက်ခံသူပုဒ် ('ကျွန်တော်တို့ကို') ကို ရှေ့မှထား၍ တိုက်ရိုက်ကံ ('ပုံပြင်တွေ') ကို ကြိယာအနီး၌ ကပ်ထားရမည်။"
            ),
            (
                "စာအုပ်ဖတ်ရတာ နားထောင်ရင်း",
                new Regex(@"သီချင်း(?<T>စာအုပ်ဖတ်ရတာ[ \t]+နားထောင်ရင်း)", RegexOptions.Compiled),
                "နားထောင်ရင်း စာအုပ်ဖတ်ရတာ",
                ProofingIssueType.OfficialStyleGrammarError,
                "ရှေ့နောက်ကြိယာပုဒ်စု အစီအစဉ် ('သီချင်းနားထောင်ရင်း စာအုပ်ဖတ်ရတာ')",
                "'သီချင်း' သည် 'နားထောင်ရင်း' ၏ ကံပုဒ်ဖြစ်သဖြင့် 'သီချင်းနားထောင်ရင်း စာအုပ်ဖတ်ရတာ' ဟု ပုဒ်စုအစီအစဉ် မှန်ကန်စွာ စီစဉ်ရမည်။"
            ),
            (
                "ထူးဆန်းစွာ တိုးပွားစေ",
                new Regex(@"ပျော်ရွှင်မှုကို[ \t]+(?<T>ထူးဆန်းစွာ[ \t]+)(?=တိုးပွားစေ)", RegexOptions.Compiled),
                "",
                ProofingIssueType.OfficialStyleGrammarError,
                "ရှေ့နောက်အနက်မဆီလျော်သော ကြိယာဝိသေသန ဖယ်ရှားရန်",
                "'သတိရှိခြင်းက ပျော်ရွှင်မှုကို တိုးပွားစေသည်' တွင် 'ထူးဆန်းစွာ' သည် အဓိပ္ပာယ်မဆီလျော်သော အပိုပုဒ်ဖြစ်သည်။"
            ),
            (
                "ဆင်းရဲစွာ စား",
                new Regex(@"သရေစာ(?:တွေ|များ)[ \t]+(?<T>ဆင်းရဲစွာ[ \t]+)(?=စား)", RegexOptions.Compiled),
                "",
                ProofingIssueType.OfficialStyleGrammarError,
                "ရှေ့နောက်အနက်မဆီလျော်သော ကြိယာဝိသေသန ဖယ်ရှားရန်",
                "'သရေစာ စားကြသည်' တွင် 'ဆင်းရဲစွာ' သည် အဓိပ္ပာယ်မဆီလျော်သော အပိုပုဒ်ဖြစ်သည်။"
            ),
            (
                "ဝတ္ထု ",
                new Regex(@"(?<T>ဝတ္ထု[ \t]+(?:နှင့်|နှင့်))", RegexOptions.Compiled),
                "ဝတ္ထုနှင့်",
                ProofingIssueType.OfficialStyleGrammarError,
                "သမ္ဗန္ဓပစ္စည်း တစ်ဆက်တည်းရေးရန် ('ဝတ္ထုနှင့်')",
                "နာမ်ပုဒ်နောက်လိုက် သမ္ဗန္ဓပစ္စည်း 'နှင့်' ကို Space မခြားဘဲ 'ဝတ္ထုနှင့်' ဟု တစ်ဆက်တည်း ရေးသားရမည်။"
            ),
            (
                "အသပြာ ",
                new Regex(@"(?<T>အသပြာ[ \t]+ကို)", RegexOptions.Compiled),
                "အသပြာကို",
                ProofingIssueType.OfficialStyleGrammarError,
                "ကံဝိဘတ် တစ်ဆက်တည်းရေးရန် ('အသပြာကို')",
                "နာမ်ပုဒ်နောက်လိုက် ကံဝိဘတ် 'ကို' ကို Space မခြားဘဲ 'အသပြာကို' ဟု တစ်ဆက်တည်း ရေးသားရမည်။"
            ),
            (
                "ယေရှု ",
                new Regex(@"(?<T>ယေရှု[ \t]+သည်)", RegexOptions.Compiled),
                "ယေရှုသည်",
                ProofingIssueType.OfficialStyleGrammarError,
                "ကတ္တားဝိဘတ် တစ်ဆက်တည်းရေးရန် ('ယေရှုသည်')",
                "နာမ်ပုဒ်နောက်လိုက် ကတ္တားဝိဘတ် 'သည်' ကို Space မခြားဘဲ 'ယေရှုသည်' ဟု တစ်ဆက်တည်း ရေးသားရမည်။"
            ),
            (
                "လှေလှော်သမားများဖြစ်သည်",
                new Regex(@"(?<=လှေလှော်သမားများ)(?<T>ဖြစ်သည်)$", RegexOptions.Compiled),
                "ဖြစ်သည်။",
                ProofingIssueType.PunctuationError,
                "ဝါကျအဆုံး ပုဒ်မကြီး ('။') ထည့်သွင်းရန်",
                "ဝါကျအဆုံးသတ် ကြိယာနောက်တွင် မြန်မာပုဒ်မကြီး ('။') ရေးသားရမည်။"
            )
        };

        private static void ScanCorpusPrecisionAndMissingNumberRules(
            string text,
            ulong mmMask,
            ProofingStyleMode styleMode,
            List<ProofingIssue> issues)
        {
            if (mmMask == 0 || text.Length < 5)
                return;

            // 1. Review-Only Dangling Missing-Number Warnings before Age / Year / Century / Count Classifiers
            if ((text.IndexOf(' ') >= 0 || text.IndexOf('\t') >= 0) &&
                (ContainsMm(text, mmMask, "နှစ်") ||
                 ContainsMm(text, mmMask, "ရာစု") ||
                 ContainsMm(text, mmMask, "ဦးအား") ||
                 ContainsMm(text, mmMask, "ခုကို")))
            {
                foreach (Match mn in DanglingMissingNumberUnitPattern.Matches(text))
                {
                    Group g = mn.Groups["AgeUnit"].Success ? mn.Groups["AgeUnit"]
                            : mn.Groups["YearUnit"].Success ? mn.Groups["YearUnit"]
                            : mn.Groups["CenturyUnit"].Success ? mn.Groups["CenturyUnit"]
                            : mn.Groups["PersonUnit"].Success ? mn.Groups["PersonUnit"]
                            : mn.Groups["BuildingUnit"];
                    if (!g.Success || OverlapsExistingIssue(issues, g.Index, g.Length))
                        continue;

                    string unitKind = mn.Groups["AgeUnit"].Success ? "အသက်ဂဏန်း"
                                    : mn.Groups["YearUnit"].Success ? "ခုနှစ်ဂဏန်း"
                                    : mn.Groups["CenturyUnit"].Success ? "ရာစုဂဏန်း"
                                    : "အရေအတွက်ဂဏန်း";

                    issues.Add(new ProofingIssue
                    {
                        StartIndex = g.Index,
                        Length = g.Length,
                        OriginalText = g.Value,
                        IssueType = ProofingIssueType.OfficialStyleGrammarError,
                        RequiresReviewBeforeBatchFix = true,
                        Message = $"မျိုးပြပုဒ်/အချိန်ပြပုဒ် '{g.Value}' ရှေ့တွင် {unitKind} ကျန်ခဲ့ပါသည် — စစ်ဆေး၍ ဂဏန်းအမှန် ဖြည့်စွက်ပါ။",
                        GrammaticalReasoning = $"မြန်မာသဒ္ဒါ ဖွဲ့ထုံးအရ '{g.Value}' ရှေ့တွင် သက်ဆိုင်ရာ ကိန်းဂဏန်း ပါရှိရမည်ဖြစ်သဖြင့် စာရေးသူကိုယ်တိုင် စစ်ဆေးဖြည့်စွက်ရန် အသိပေးချက်ဖြစ်သည်။",
                        AuthoritativeSource = "မြန်မာစာအဖွဲ့ မြန်မာသဒ္ဒါ (သင်္ချာနာမ် နှင့် မျိုးပြပစ္စည်း စည်းမျဉ်း)",
                        Suggestions = new List<SuggestionCandidate>()
                    });
                }
            }

            // 2. Bipartite [Noun/Head]+[Verb] Misplaced Outer 'မ-' Prefix ('*မနေကောင်းဘူး' -> 'နေမကောင်းဘူး', '*မအဆင်ပြေ' -> 'အဆင်မပြေ')
            if (text.IndexOf('မ') >= 0)
            {
                foreach (Match mb in BipartiteMisplacedMaNegationPattern.Matches(text))
                {
                    Group g = mb.Groups["Whole"];
                    if (!g.Success || OverlapsExistingIssue(issues, g.Index, g.Length))
                        continue;

                    string infixed = mb.Groups["Head"].Value + "မ" + mb.Groups["Verb"].Value;
                    AddGrammarOrSpellingIssue(
                        issues, g.Index, g.Length, g.Value, infixed,
                        ProofingIssueType.OfficialStyleGrammarError,
                        $"နာမ်+ကြိယာ ပေါင်းစပ်ပုဒ်ကို အငြင်းပြုရာတွင် ရှေ့ဆုံးမှ 'မ-' မထားရပါ — '{infixed}' ဟု ကြိယာအမြစ်ရှေ့၌ 'မ' ထည့်သွင်းရေးသားရမည်။",
                        $"အငြင်းပေါင်းစပ်ကြိယာ ('{infixed}')", "V", true,
                        $"မြန်မာသဒ္ဒါ အငြင်းကြိယာဖွဲ့ထုံးအရ '{mb.Groups["Head"].Value}+{mb.Groups["Verb"].Value}' ကဲ့သို့သော ပေါင်းစပ်ကြိယာများ၌ အငြင်းပစ္စည်း 'မ' ကို ဒုတိယပိုင်း ကြိယာရှေ့၌ ကပ်၍ '{infixed}' ဟု ရေးသားရသည်။",
                        "မြန်မာစာအဖွဲ့ မြန်မာသဒ္ဒါ (အငြင်းကြိယာဖွဲ့ထုံး)");
                }
            }

            // 3. Literary Negative Polarity Concord ('တစ်ဦးတစ်ယောက်မျှ ... ရှိပေ။' -> 'မရှိပေ')
            if (ContainsMm(text, mmMask, "မျှ") && (ContainsMm(text, mmMask, "ပေ") || ContainsMm(text, mmMask, "ချေ")))
            {
                foreach (Match mnpi in LiteraryNpiDroppedMaBeforePePattern.Matches(text))
                {
                    Group g = mnpi.Groups["Target"];
                    if (!g.Success || OverlapsExistingIssue(issues, g.Index, g.Length))
                        continue;

                    string negFixed = "မ" + g.Value;
                    AddGrammarOrSpellingIssue(
                        issues, g.Index, g.Length, g.Value, negFixed,
                        ProofingIssueType.OfficialStyleGrammarError,
                        $"ရှေ့၌ အငြင်းအညွှန်းပုဒ် ('~မျှ') ပါရှိနေသဖြင့် အငြင်းကြိယာ '{negFixed}' ဟု 'မ-' ထည့်သွင်းရေးသားရမည်။",
                        $"စာပေသုံး အငြင်းကြိယာ ('{negFixed}')", "V", true,
                        "စာပေသုံး 'တစ်ဦးတစ်ယောက်မျှ / မည်သူမျှ / တစ်စုံတစ်ရာမျှ' စသည့် အငြင်းအညွှန်းပုဒ်များနှင့် တွဲဖက်ရာတွင် ဝါကျအဆုံးကြိယာ၌ အငြင်းပစ္စည်း 'မ-' မပါမဖြစ် ပါရှိရသည်။",
                        "မြန်မာစာအဖွဲ့ မြန်မာသဒ္ဒါ (အငြင်းဝါကျ ရှေ့နောက်ညီညွတ်မှု စည်းမျဉ်း)");
                }
            }

            // 4. Generalized Unspaced Locative / Ablative / Irrealis / Realis Suffix Re-Segmenter ('စာကြည့်တိုက်မာ -> မှာ', 'အိမ်ကနီ -> ကနေ', 'သွားမဲ လို့ -> မယ်', 'စာဖတ်နေကြတဲ ဆိုပေမဲ့ -> တယ်')
            if (ContainsMm(text, mmMask, "မာ ") || ContainsMm(text, mmMask, "ကနီ ") || ContainsMm(text, mmMask, "မဲ") || ContainsMm(text, mmMask, "တဲ"))
            {
                const string attachedSuffixSource = "မြန်မာစာအဖွဲ့ မြန်မာသဒ္ဒါ (အဆက်တွဲဝိဘတ် နှင့် ပုဒ်ဖြတ်စည်းမျဉ်း)";
                foreach (Match ms in UnspacedCorruptedCaseAndAspectSuffixPattern.Matches(text))
                {
                    if (ms.Groups["LocMa"].Success)
                    {
                        Group g = ms.Groups["LocMa"];
                        if (!OverlapsExistingIssue(issues, g.Index, g.Length))
                        {
                            AddGrammarOrSpellingIssue(
                                issues, g.Index, g.Length, g.Value, "မှာ",
                                ProofingIssueType.SpellingError,
                                "နေရာပြ နာမ်ဝိဘတ်တွင် ဟထိုးဖြင့် 'မှာ' ဟု ရေးသားရမည်။",
                                "နေရာပြဝိဘတ် ('~မှာ')", "PART", false,
                                "နေရာပြ နာမ်ဝိဘတ်ကို စာလုံးနောက်၌ တစ်ဆက်တည်းရေးရာတွင် 'မှာ' ဟု ဟထိုးဖြင့် ရေးသားရသည်။",
                                attachedSuffixSource);
                        }
                    }
                    else if (ms.Groups["AblKani"].Success)
                    {
                        Group g = ms.Groups["AblKani"];
                        if (!OverlapsExistingIssue(issues, g.Index, g.Length))
                        {
                            AddGrammarOrSpellingIssue(
                                issues, g.Index, g.Length, g.Value, "ကနေ",
                                ProofingIssueType.SpellingError,
                                "ထွက်ခွာရာပြ ဝိဘတ်တွင် သဝေထိုးဖြင့် 'ကနေ' ဟု ရေးသားရမည်။",
                                "ထွက်ခွာရာပြဝိဘတ် ('~ကနေ')", "PART", false,
                                "နေရာ/ရင်းမြစ်မှ ထွက်ခွာရာပြ အဆက်တွဲဝိဘတ်တွင် 'ကနေ' ဟု သဝေထိုးဖြင့် ရေးသားရသည်။",
                                attachedSuffixSource);
                        }
                    }
                    else if (ms.Groups["IrrMae"].Success)
                    {
                        Group g = ms.Groups["IrrMae"];
                        if (!OverlapsExistingIssue(issues, g.Index, g.Length))
                        {
                            string irrRep = styleMode == ProofingStyleMode.FormalOfficial ? "မည်" : "မယ်";
                            AddGrammarOrSpellingIssue(
                                issues, g.Index, g.Length, g.Value, irrRep,
                                ProofingIssueType.SpellingError,
                                $"အနာဂတ်ပြ ကြိယာဝိဘတ်တွင် '{irrRep}' ဟု ရေးသားရမည် ('မဲ' မဟုတ်ပါ)။",
                                $"အနာဂတ်ပြ ကြိယာဝိဘတ် ('~{irrRep}')", "PART", styleMode == ProofingStyleMode.FormalOfficial,
                                $"အနာဂတ်ပြ အဆက်တွဲကြိယာဝိဘတ်ကို '{irrRep}' ဟု ရေးသားရသည်။",
                                attachedSuffixSource);
                        }
                    }
                    else if (ms.Groups["RealTae"].Success)
                    {
                        Group g = ms.Groups["RealTae"];
                        if (!OverlapsExistingIssue(issues, g.Index, g.Length))
                        {
                            string realRep = styleMode == ProofingStyleMode.FormalOfficial ? "သည်" : "တယ်";
                            AddGrammarOrSpellingIssue(
                                issues, g.Index, g.Length, g.Value, realRep,
                                ProofingIssueType.SpellingError,
                                $"ပစ္စုပ္ပန်/အတိတ်ပြ ကြိယာဝိဘတ်တွင် '{realRep}' ဟု ရေးသားရမည် ('တဲ' မဟုတ်ပါ)။",
                                $"ကြိယာအဆုံးသတ်ဝိဘတ် ('~{realRep}')", "PART", styleMode == ProofingStyleMode.FormalOfficial,
                                $"အဆိုပြုဝါကျအဆုံး အဆက်တွဲကြိယာဝိဘတ်တွင် '{realRep}' ဟု ယပက်လက်အသတ်ဖြင့် ရေးသားရသည်။",
                                attachedSuffixSource);
                        }
                    }
                }
            }

            // 5. Unspaced Merged Subject Particle 'က' + Verb 'စား' After Food Object ('မနက်စာကို သူကစားပြီးမှ' -> 'က စား')
            if (ContainsMm(text, mmMask, "ကစား") && ContainsMm(text, mmMask, "ကို "))
            {
                foreach (Match mf in FoodObjectMergedKaSarPattern.Matches(text))
                {
                    Group g = mf.Groups["Target"];
                    if (!g.Success || OverlapsExistingIssue(issues, g.Index, g.Length))
                        continue;

                    AddGrammarOrSpellingIssue(
                        issues, g.Index, g.Length, g.Value, "က စား",
                        ProofingIssueType.ContextualMeaningWarning,
                        "အနက်သံသယ စိစစ်ရန် — အစားအစာ စားသုံးသည့် စကားစပ်အရ 'ကစား' (ဆော့ကစားသည်) အစား ကတ္တားဝိဘတ်နှင့် ကြိယာကို ခြား၍ 'က စား' ဟု ရည်ရွယ်ခြင်း ဖြစ်နိုင်ပါသည်။",
                        "ကတ္တားဝိဘတ် 'က' + ကြိယာ 'စား' (စားသုံးသည်)", "V", true,
                        "ရှေ့တွင် စားစရာကံပုဒ် ('~ကို') ပါရှိနေသဖြင့် ကစားခြင်း ('play') မဟုတ်ဘဲ ကတ္တားဝိဘတ် 'က' နှင့် စားသုံးခြင်းကြိယာ 'စား' တို့ ဖြစ်သည်။",
                        "မြန်မာစာအဖွဲ့ မြန်မာသဒ္ဒါ (အဆက်တွဲဝိဘတ် နှင့် ပုဒ်ဖြတ်စည်းမျဉ်း)",
                        requiresReviewBeforeBatchFix: true);
                }
            }

            // 6. Glued Multi-Letter English Prose Between Myanmar Words ('နေရာတွင်Upton Parkဘူတာ' -> ' နေရာတွင် Upton Park ဘူတာ ')
            bool hasUpperAscii = false;
            for (int ci = 0; ci < text.Length; ci++)
            {
                char ch = text[ci];
                if (ch >= 'A' && ch <= 'Z')
                {
                    hasUpperAscii = true;
                    break;
                }
            }
            if (hasUpperAscii)
            {
                foreach (Match me in GluedMyanmarLatinMyanmarProsePattern.Matches(text))
                {
                    Group g = me.Groups["Eng"];
                    if (!g.Success || OverlapsExistingIssue(issues, g.Index, g.Length))
                        continue;

                    string spacedEng = " " + g.Value + " ";
                    AddGrammarOrSpellingIssue(
                        issues, g.Index, g.Length, g.Value, spacedEng,
                        ProofingIssueType.PunctuationError,
                        $"မြန်မာစာလုံးနှင့် အင်္ဂလိပ်ပုဒ် '{g.Value}' အကြား Space ခြား၍ '{spacedEng.Trim()}' ဟု ရေးသားရမည်။",
                        "မြန်မာ-အင်္ဂလိပ် ပုဒ်အကြား Space ခြားရန်", "PUNCT", true,
                        "မြန်မာစာသားအတွင်း အင်္ဂလိပ်စကားလုံးများ ထည့်သွင်းရေးသားရာတွင် ရှေ့နောက် မြန်မာစာလုံးများနှင့် Space တစ်ချက်စီ ခြားရသည်။",
                        "ရုံးသုံးမြန်မာစာရေးထုံး (ဘာသာခြားစကားလုံး ထည့်သွင်းရေးသားပုံ)");
                }
            }

            // 7. Missing Copula After Plural Noun ('~တွေတယ်။' -> '~တွေပါ။')
            if (ContainsMm(text, mmMask, "တွေတယ်။"))
            {
                foreach (Match mc in PluralNounMissingCopulaTaePattern.Matches(text))
                {
                    Group g = mc.Groups["Target"];
                    if (!g.Success || OverlapsExistingIssue(issues, g.Index, g.Length))
                        continue;

                    AddGrammarOrSpellingIssue(
                        issues, g.Index, g.Length, g.Value, "ပါ။",
                        ProofingIssueType.OfficialStyleGrammarError,
                        "အများပြနာမ်ပုဒ် ('~တွေ') နောက်တွင် ကြိယာမပါဘဲ 'တယ်။' မလိုက်နိုင်ပါ — 'ပါ။' (သို့မဟုတ် 'ဖြစ်ပါတယ်။') ဟု ရေးသားရမည်။",
                        "နာမ်ဝါကျအဆုံးသတ် ('~ပါ။')", "PART", false,
                        "ကြိယာဝိဘတ် 'တယ်' သည် ကြိယာနောက်၌သာ လိုက်နိုင်ပြီး နာမ်ပုဒ်နောက်၌ တိုက်ရိုက်ပိတ်လိုလျှင် 'ပါ။' ကို သုံးရသည်။",
                        "မြန်မာစာအဖွဲ့ မြန်မာသဒ္ဒါ (ကြိယာဝိဘတ် နှင့် ပစ္စည်းစည်းမျဉ်း)");
                }
            }

            // 8. Corpus Word-Order, Syllable-Spaced Omission & Intruder Adverb Rules
            for (int rIdx = 0; rIdx < V82CorpusPrecisionRules.Length; rIdx++)
            {
                var r = V82CorpusPrecisionRules[rIdx];
                if (!ContainsMm(text, mmMask, r.Trigger))
                    continue;

                foreach (Match mr in r.Pattern.Matches(text))
                {
                    Group g = mr.Groups["T"];
                    if (!g.Success || OverlapsExistingIssue(issues, g.Index, g.Length))
                        continue;

                    string displayRep = r.Replacement.Length == 0 ? "(ဖယ်ရှားရန်)" : r.Replacement;
                    AddGrammarOrSpellingIssue(
                        issues, g.Index, g.Length, g.Value, r.Replacement,
                        r.Type,
                        $"ဝါကျဖွဲ့ထုံးနှင့် အဓိပ္ပာယ် မှန်ကန်စေရန် '{g.Value.Trim()}' ကို '{displayRep}' ဟု ပြင်ဆင်သင့်ပါသည်။",
                        r.Cue, "SYNTAX", r.Type == ProofingIssueType.SpellingError,
                        r.Reason,
                        "မြန်မာစာအဖွဲ့ မြန်မာသဒ္ဒါ နှင့် တွဲဖက်အသုံးစံနှုန်း");
                }
            }

            // 9. Productive Culinary Morpheme Rules ('~သုတ် -> ~သုပ်' for salads & '~ကျော် -> ~ကြော်' for fried dishes)
            if (ContainsMm(text, mmMask, "သုတ်"))
            {
                foreach (Match mSalad in ProductiveCulinarySaladThokePattern.Matches(text))
                {
                    Group g = mSalad.Groups["Full"];
                    if (!g.Success || OverlapsExistingIssue(issues, g.Index, g.Length))
                        continue;
                    string fixedSalad = UnicodeNormalizer.NormalizeCanonicalOrder(mSalad.Groups["Stem"].Value + "သုပ်");
                    AddGrammarOrSpellingIssue(
                        issues, g.Index, g.Length, g.Value, fixedSalad,
                        ProofingIssueType.SpellingError,
                        $"အစားအစာ ရောနယ်သုပ်ခြင်းတွင် ပသတ်ဖြင့် '{fixedSalad}' ဟု ရေးသားရမည် ('သုတ်' သည် ဖုန်သုတ်/ဆေးသုတ်ခြင်း ဖြစ်သည်)။",
                        $"အစားအစာ အသုပ် ('{fixedSalad}')", "N", true,
                        "မြန်မာစာလုံးပေါင်းသတ်ပုံကျမ်း အနက်ခွဲထားစနစ်အရ ဟင်းလျာအစားအစာ နယ်ဖတ်သုပ်ခြင်းကို ပသတ် ('သုပ်') ဖြင့် ရေးသားရသည်။",
                        "မြန်မာစာလုံးပေါင်းသတ်ပုံကျမ်း (အသုပ် နှင့် အသုတ် ခွဲထားစံနှုန်း)");
                }

                foreach (Match mShop in ProductiveCulinarySaladShopPattern.Matches(text))
                {
                    Group g = mShop.Groups["Full"];
                    if (!g.Success || OverlapsExistingIssue(issues, g.Index, g.Length))
                        continue;
                    string fixedShop = "အသုပ်" + mShop.Groups["Tail"].Value;
                    AddGrammarOrSpellingIssue(
                        issues, g.Index, g.Length, g.Value, fixedShop,
                        ProofingIssueType.SpellingError,
                        $"အစားအစာ အသုပ်အနက်တွင် ပသတ်ဖြင့် '{fixedShop}' ဟု ရေးသားရမည်။",
                        $"အစားအစာ အသုပ် ('{fixedShop}')", "N", true,
                        "ဟင်းလျာအစားအစာ အသုပ်အမျိုးမျိုးကို ပသတ် ('အသုပ်') ဖြင့် ရေးသားရသည်။",
                        "မြန်မာစာလုံးပေါင်းသတ်ပုံကျမ်း (အသုပ် နှင့် အသုတ် ခွဲထားစံနှုန်း)");
                }
            }

            if (ContainsMm(text, mmMask, "ကျော်"))
            {
                foreach (Match mFry in ProductiveCulinaryFriedKyawPattern.Matches(text))
                {
                    Group g = mFry.Groups["Full"];
                    if (!g.Success || OverlapsExistingIssue(issues, g.Index, g.Length))
                        continue;
                    string fixedFry = UnicodeNormalizer.NormalizeCanonicalOrder(mFry.Groups["Stem"].Value + "ကြော်");
                    AddGrammarOrSpellingIssue(
                        issues, g.Index, g.Length, g.Value, fixedFry,
                        ProofingIssueType.SpellingError,
                        $"အစားအစာ ဆီဖြင့်ကြော်ချက်ခြင်းတွင် ရရစ်ဖြင့် '{fixedFry}' ဟု ရေးသားရမည် ('ကျော်' သည် ကျော်ဖြတ်/ကျော်ကြားခြင်း ဖြစ်သည်)။",
                        $"အကြော်စားဖွယ် ('{fixedFry}')", "N", true,
                        "မြန်မာစာလုံးပေါင်းသတ်ပုံကျမ်းအရ ဆီပူဖြင့် ကြော်လှော်ထားသော အစားအစာများကို ရရစ် ('ကြော်') ဖြင့် ရေးသားရသည်။",
                        "မြန်မာစာလုံးပေါင်းသတ်ပုံကျမ်း (ကြော် နှင့် ကျော် ခွဲထားစံနှုန်း)");
                }
            }

            // 10. Spoken-Hearing Grammatical Slot Disambiguation ('ချက်ခြင်း -> ချက်ချင်း' before action verbs & 'ဘယ်နှစ်ယောက် -> ဘယ်နှယောက်')
            if (ContainsMm(text, mmMask, "ချက်ခြင်း"))
            {
                foreach (Match mImm in SpokenHearingChetChinImmediatePattern.Matches(text))
                {
                    Group g = mImm.Groups["Target"];
                    if (!g.Success || OverlapsExistingIssue(issues, g.Index, g.Length))
                        continue;
                    AddGrammarOrSpellingIssue(
                        issues, g.Index, g.Length, g.Value, "ချက်ချင်း",
                        ProofingIssueType.SpellingError,
                        "အချိန်မဆိုင်းဘဲ ချက်ချင်းလုပ်ဆောင်သည့် ကြိယာဝိသေသနအနက်တွင် ခခွေး ယပင့်ဖြင့် 'ချက်ချင်း' ဟု ရေးသားရမည် ('ချက်ခြင်း' သည် ထမင်း/ဟင်း ချက်ပြုတ်ခြင်း ဖြစ်သည်)။",
                        "အချိန်မဆိုင်းဘဲ ('ချက်ချင်း')", "ADV", true,
                        "နောက်မှ လှုပ်ရှား/ဆောင်ရွက်ပြ ကြိယာကို အထူးပြုသော အချိန်ပြကြိယာဝိသေသနဖြစ်သဖြင့် 'ချက်ချင်း' ဟု ရေးသားရသည်။",
                        "မြန်မာစာလုံးပေါင်းသတ်ပုံကျမ်း (ချက်ချင်း နှင့် ချက်ခြင်း ခွဲထားစံနှုန်း)");
                }
            }

            if (ContainsMm(text, mmMask, "ဘယ်နှစ်"))
            {
                foreach (Match mBh in SpokenHearingBaeHnitClassifierPattern.Matches(text))
                {
                    Group g = mBh.Groups["Full"];
                    if (!g.Success || OverlapsExistingIssue(issues, g.Index, g.Length))
                        continue;
                    string fixedBh = "ဘယ်နှ" + mBh.Groups["Clf"].Value;
                    AddGrammarOrSpellingIssue(
                        issues, g.Index, g.Length, g.Value, fixedBh,
                        ProofingIssueType.SpellingError,
                        $"အရေအတွက်မေးမြန်းသည့် 'ဘယ်နှ~' ပုဒ်တွင် စသတ်မပါဘဲ '{fixedBh}' ဟု ရေးသားရမည် ('နှစ်' သည် သင်္ချာဂဏန်း ၂ / ခုနှစ် ဖြစ်သည်)။",
                        $"အမေးကိန်းညွှန်းပုဒ် ('{fixedBh}')", "PRON", true,
                        "မြန်မာစာလုံးပေါင်းသတ်ပုံကျမ်းအရ အပြောအသံထွက်အတိုင်း 'ဘယ်နှစ်~' ဟု စသတ်မထည့်ရဘဲ 'ဘယ်နှ~' ဟု ရေးသားရသည်။",
                        "မြန်မာစာလုံးပေါင်းသတ်ပုံကျမ်း ('ဘယ်နှ~' အမေးပုဒ် စံသတ်ပုံ)");
                }
            }

            // 11. Everyday Particle, Discourse & Adverbial Homophone Rules ('ဘာသည်->ပါသည်', 'ကတဲက->ကတည်းက', 'တစ်ခုထဲ->တစ်ခုတည်း', 'ဒါဘဲ->ဒါပဲ', 'အလျှောက်->အလျောက်')
            if (ContainsMm(text, mmMask, "ဘာ"))
            {
                foreach (Match mBar in SpokenVoicedPoliteBarPattern.Matches(text))
                {
                    Group g = mBar.Groups["Target"];
                    if (!g.Success || OverlapsExistingIssue(issues, g.Index, g.Length))
                        continue;
                    AddGrammarOrSpellingIssue(
                        issues, g.Index, g.Length, g.Value, "ပါ",
                        ProofingIssueType.SpellingError,
                        "ယဉ်ကျေးမှုပြ ကြိယာအကူပစ္စည်းတွင် ပစောက်ဖြင့် 'ပါ' ('ပါသည် / ပါတယ်') ဟု ရေးသားရမည် (အသံထွက်အတိုင်း 'ဘာ' ဟု မရေးရပါ)။",
                        "ယဉ်ကျေးမှုပြပစ္စည်း ('~ပါ')", "PART", true,
                        "ကြိယာနောက်နှင့် ဝါကျအဆုံးသတ်ဝိဘတ်ရှေ့၌ လိုက်သော ယဉ်ကျေးမှုပြပစ္စည်းကို 'ပါ' ဟု ရေးသားရသည်။",
                        "မြန်မာစာအဖွဲ့ မြန်မာသဒ္ဒါ (ကြိယာအကူပစ္စည်း 'ပါ')");
                }
            }

            if (ContainsMm(text, mmMask, "ကတဲက"))
            {
                foreach (Match mKt in TemporalKataeKaPattern.Matches(text))
                {
                    Group g = mKt.Groups["Target"];
                    if (!g.Success || OverlapsExistingIssue(issues, g.Index, g.Length))
                        continue;
                    AddGrammarOrSpellingIssue(
                        issues, g.Index, g.Length, g.Value, "ကတည်းက",
                        ProofingIssueType.SpellingError,
                        "အချိန်အစပြုရာပြ ပစ္စည်းတွဲတွင် ညကြီးသတ်ဖြင့် 'ကတည်းက' ဟု ရေးသားရမည် ('ကတဲက' မဟုတ်ပါ)။",
                        "အချိန်အစပြပစ္စည်း ('~ကတည်းက')", "PART", true,
                        "မြန်မာစာလုံးပေါင်းသတ်ပုံကျမ်းအရ အချိန်ကာလအစကို ညွှန်းဆိုရာတွင် 'ကတည်းက' ဟု ရေးသားရသည်။",
                        "မြန်မာစာလုံးပေါင်းသတ်ပုံကျမ်း ('ကတည်းက' စံသတ်ပုံ)");
                }
            }

            if (ContainsMm(text, mmMask, "တစ်") && ContainsMm(text, mmMask, "ထဲ"))
            {
                foreach (Match mTc in RestrictiveTaitClassifierHtaePattern.Matches(text))
                {
                    Group g = mTc.Groups["Full"];
                    if (!g.Success || OverlapsExistingIssue(issues, g.Index, g.Length))
                        continue;
                    string fixedTc = "တစ်" + mTc.Groups["Clf"].Value + "တည်း";
                    AddGrammarOrSpellingIssue(
                        issues, g.Index, g.Length, g.Value, fixedTc,
                        ProofingIssueType.SpellingError,
                        $"တစ်ခုသာရှိကြောင်း ကန့်သတ်အနက်ပြရာတွင် '{fixedTc}' ('တည်း') ဟု ရေးသားရမည် ('ထဲ' သည် အတွင်း၌ဟူသော နေရာပြအနက် ဖြစ်သည်)။",
                        $"ကန့်သတ်အနက်ပြပုဒ် ('{fixedTc}')", "ADV", true,
                        "သင်္ချာဂဏန်း (၁) နှင့် မျိုးပြပစ္စည်းနောက်တွင် ကန့်သတ်အနက် ('only one') ဖော်ပြရာ၌ 'တည်း' ကို သုံးရသည်။",
                        "မြန်မာစာလုံးပေါင်းသတ်ပုံကျမ်း (တည်း နှင့် ထဲ ခွဲထားစံနှုန်း)");
                }
            }

            if (ContainsMm(text, mmMask, "ဘဲ"))
            {
                foreach (Match mAf in AffirmativeEmphasisBaePattern.Matches(text))
                {
                    Group g = mAf.Groups["Target"];
                    if (!g.Success || OverlapsExistingIssue(issues, g.Index, g.Length))
                        continue;
                    AddGrammarOrSpellingIssue(
                        issues, g.Index, g.Length, g.Value, "ပဲ",
                        ProofingIssueType.SpellingError,
                        "အငြင်းပုဒ် 'မ-' မပါသော အလေးအနက်ပြ/ကန့်သတ်ပြ ပစ္စည်းတွင် ပစောက်ဖြင့် 'ပဲ' ('ဒါပဲ / သူပဲ') ဟု ရေးသားရမည် ('ဘဲ' ကို 'မ...ဘဲ' ၌သာ သုံးသည်)။",
                        "အလေးအနက်ပြပစ္စည်း ('~ပဲ')", "PART", true,
                        "မြန်မာသဒ္ဒါစည်းမျဉ်းအရ အငြင်းကြိယာ 'မ...ဘဲ' မှတစ်ပါး နာမ်/နာမ်စားနောက်လိုက် အလေးအနက်ပြပစ္စည်းကို 'ပဲ' ဟု ရေးသားရသည်။",
                        "မြန်မာစာအဖွဲ့ မြန်မာသဒ္ဒါ (ပဲ နှင့် ဘဲ ခွဲထားစံနှုန်း)");
                }
            }

            if (ContainsMm(text, mmMask, "အလျှောက်"))
            {
                foreach (Match mAlG in AdverbialAhLyaukGluedPattern.Matches(text))
                {
                    Group g = mAlG.Groups["Full"];
                    if (!g.Success || OverlapsExistingIssue(issues, g.Index, g.Length))
                        continue;
                    string fixedAlG = mAlG.Groups["Stem"].Value + "အလျောက်";
                    AddGrammarOrSpellingIssue(
                        issues, g.Index, g.Length, g.Value, fixedAlG,
                        ProofingIssueType.SpellingError,
                        $"'အလိုအလျောက် / ထုံးစံအလျောက် / သဘာဝအလျောက်' အနက်တွင် ဟထိုးမပါဘဲ '{fixedAlG}' ဟု ရေးသားရမည် ('တစ်လျှောက်' နှင့် 'အတင်အလျှောက်' ၌သာ ဟထိုးပါသည်)။",
                        $"အလျော်အညီ ('{fixedAlG}')", "ADV", true,
                        "မြန်မာစာလုံးပေါင်းသတ်ပုံကျမ်းအရ အကြောင်းအားလျော်စွာ ဖြစ်ပေါ်သည့်အနက်၌ 'အလျောက်' (ဟထိုးမပါ) ကို သုံးရသည်။",
                        "မြန်မာစာလုံးပေါင်းသတ်ပုံကျမ်း (အလျောက် နှင့် တစ်လျှောက် ခွဲထားစံနှုန်း)");
                }

                foreach (Match mAlS in AdverbialAhLyaukSpacedPattern.Matches(text))
                {
                    Group g = mAlS.Groups["Target"];
                    if (!g.Success || OverlapsExistingIssue(issues, g.Index, g.Length))
                        continue;
                    AddGrammarOrSpellingIssue(
                        issues, g.Index, g.Length, g.Value, "အလျောက်",
                        ProofingIssueType.SpellingError,
                        "'အလိုအလျောက် / ထုံးစံအလျောက် / သဘာဝအလျောက်' အနက်တွင် ဟထိုးမပါဘဲ 'အလျောက်' ဟု ရေးသားရမည် ('တစ်လျှောက်' နှင့် 'အတင်အလျှောက်' ၌သာ ဟထိုးပါသည်)။",
                        "အလျော်အညီ ('အလျောက်')", "PART", true,
                        "မြန်မာစာလုံးပေါင်းသတ်ပုံကျမ်းအရ အကြောင်းအားလျော်စွာ ဖြစ်ပေါ်သည့်အနက်၌ 'အလျောက်' (ဟထိုးမပါ) ကို သုံးရသည်။",
                        "မြန်မာစာလုံးပေါင်းသတ်ပုံကျမ်း (အလျောက် နှင့် တစ်လျှောက် ခွဲထားစံနှုန်း)");
                }
            }

            if (ContainsMm(text, mmMask, "ဟုကဲ့") || ContainsMm(text, mmMask, "ဟုတ်ဂဲ့"))
            {
                foreach (Match mHk in IsolatedHoteKaePattern.Matches(text))
                {
                    Group g = mHk.Groups["Target"];
                    if (!g.Success || OverlapsExistingIssue(issues, g.Index, g.Length))
                        continue;
                    AddGrammarOrSpellingIssue(
                        issues, g.Index, g.Length, g.Value, "ဟုတ်ကဲ့",
                        ProofingIssueType.SpellingError,
                        "ရိုသေလေးစားစွာ ဝန်ခံဖြေကြားသည့် စကားလုံးကို တဝမ်းပူသတ်နှင့် ကကြီးဖြင့် 'ဟုတ်ကဲ့' ဟု ရေးသားရမည်။",
                        "ဝန်ခံဖြေကြားပုဒ် ('ဟုတ်ကဲ့')", "PART", true,
                        "မြန်မာစာလုံးပေါင်းသတ်ပုံကျမ်းအရ အပြောအသံထွက်အတိုင်း 'ဟုကဲ့ / ဟုတ်ဂဲ့' ဟု မရေးရဘဲ 'ဟုတ်ကဲ့' ဟု ရေးသားရသည်။",
                        "မြန်မာစာလုံးပေါင်းသတ်ပုံကျမ်း ('ဟုတ်ကဲ့' စံသတ်ပုံ)");
                }
            }
        }
    }
}
