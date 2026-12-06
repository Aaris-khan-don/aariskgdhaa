# aaris — फॉरेंसिक बग, स्टटर और जीवनचक्र ऑडिट

**स्थिति: समीक्षा योग्य draft; अंतिम publication, merge और Codespace sync बाकी हैं।** मुख्य fixes और उनके स्वीकार किए परीक्षण नीचे दर्ज हैं। अंतिम दो refinements का पूरा verification मौजूदा Codespace connection लौटने पर पूरा होना है; इस दस्तावेज़ को अभी final completion receipt न पढ़ें। यह Docs-only checkpoint स्वीकार किए evidence को सुरक्षित रखने के लिए है; इससे runtime source या Codespace की स्थानीय working files नहीं बदलतीं।

**तारीख:** 6 दिसंबर 2026, भारतीय समय।
**Repository:** `sundamunda299-rok/Unity-Game-Aris`
**Unity:** `6000.3.26f1`
**PR:** [#141](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/141)
**तुलना का baseline:** `28461cd8a8eb4a3c5f9b55b827a0281fd44d0cae`
**मुख्य functional/source snapshot:** `7be322db76c970a2b89ed70ebe5805d7893dfc02`, tree `1b46cfd184648d7532b3ea3688f40f5ac7440220`।

## 1. निष्कर्ष और प्रमाण का दायरा

ऑडिट में आवश्यक streaming काम के अनिश्चित समय तक टलने, अधूरी vehicle-material तैयारी के बीच निर्माण शुरू होने, governor sampling के diagnostics पर निर्भर रहने, delayed engine audio के दोबारा न जुड़ने, रद्द किए FRAG touch के release पर grenade फेंक देने और suspended player input/lifecycle cleanup की वास्तविक कमजोरियाँ मिलीं। PR में आठ runtime scripts में इन failure routes को सुधारा गया है। नीचे हर सुधार के लिए कारण, व्यवहार और परीक्षण अलग दर्ज हैं।

पुराने एजेंट के निष्कर्ष को अंतिम प्रमाण नहीं माना गया। वर्तमान Git source, runtime differences, native reports, raw frame CSV, error logs, source hashes और GitHub workflow results दोबारा पढ़े गए। कुछ पुराने सफल दिखने वाले आँकड़ों को अंतिम performance प्रमाण से हटाना आवश्यक था: सड़क के दोनों तुलना-runs वास्तव में रुके थे; दोनों में अलग वाहन थे; कुछ पुराने vehicle timings में profiler scope अंतिम source से अलग था; allocation calibration विफल होने पर `-1` को zero allocation नहीं कहा जा सकता। ये सीमाएँ इस रिपोर्ट में बनी हुई हैं।

**सुधारे गए paths का functional और compilation प्रमाण उपलब्ध है। वास्तविक Snapdragon 680 / Adreno 610 पर सारे स्टटर समाप्त हो गए हैं, ऐसा प्रमाण उपलब्ध नहीं है।** इन performance captures में Null graphics backend था, इसलिए scene का GPU rendering cost नहीं मापा गया। उनके 16.7 ms के paced frames को Android FPS, draw-call लागत, transparent overdraw या thermal stability का परिणाम नहीं माना गया। अलग shader compilation gate ने native OpenGLCore context इस्तेमाल किया; उसका उद्देश्य और प्रमाण अलग है।

घर में कोई नया interactive दरवाज़ा या खिड़की प्रणाली नहीं जोड़ी गई। Scene, prefab, shader, texture और quality-setting payload को इस सुधार में नहीं बदला गया। GPU माप के बिना shadows या दृश्य गुणवत्ता घटाकर performance दावा नहीं बनाया गया।

### प्रमाण की चार श्रेणियाँ

| श्रेणी | क्या स्वीकार किया गया | उपयोग की सीमा |
|---|---|---|
| मुख्य 7be snapshot से hash-matched | Frozen V4 source gate, Android managed compile, V4 moving-car final-zone | उस snapshot/scenario का प्रत्यक्ष प्रमाण; बाद की diagnostic/QA refinements के final gates अलग दर्ज हैं |
| प्रस्तावित अंतिम continuation के स्पष्ट source hashes | 59-file manifest `ea313851…`; startup QA `53205148…` तथा World `e58264e0…` का indexing-enabled positive native चरण स्वीकार हुआ; पूर्ण negative/restoration परिणाम तथा अंतिम source/Android repeat अभी लंबित | तैयार runner या पुराने commit की CI को इस पूरे नए candidate का PASS नहीं माना गया |
| सम्बंधित source समान, व्यापक fixture में छोटा ज्ञात अंतर | पुराने input/audio/lifecycle/assets और पुराने paired vehicle reports | समान production paths का functional प्रमाण; पूरे fixture को exact final performance run नहीं कहा गया |
| ऐतिहासिक profiler trace | Cold Hatchback में Mono.JIT की पहचान | कारण समझने में उपयोगी; अंतिम commit या फोन की acceptance नहीं |

## 2. वास्तविक समस्याएँ और रखे गए सुधार

| समस्या और root cause | सुधार से नया व्यवहार | प्रमाण / प्रमुख स्रोत |
|---|---|---|
| जरूरी पास का streaming/vehicle/rival काम optional GPU veto के पीछे बार-बार टल सकता था। | प्रत्येक आवश्यक काम को नियंत्रित 0.5-second retry मिलता है; CPU reserve, thermal, alive/landed/unpaused state, native completion और एक frame में ownership की शर्तें बनी रहती हैं। Deferred rival को सफल spawn नहीं गिना जाता। | `AarisMobileStreamingFrameGate.cs`, `AarisVehicleWorld.cs`, `AarisOfflineBRDirector.cs`; production-body admission/negative-mutation validators। |
| Vehicle Build, yield कर रही material तैयारी से आगे निकल सकता था; wheel materials की readiness अधूरी थी। | Body और wheel की source identity तथा सामग्री तैयार होने पर ही Build होता है। तैयारी में एक admitted slice में एक नई conversion; disable/low-memory के बाद वैध पुनःप्रयास। | `AarisVehicleWorld.cs`; baseline में चारों models की race, candidate में refusal और zero synchronous authored-material conversion। |
| पहले से उपयोग योग्य borrowed source material की classification दोहरती थी और ownership अस्पष्ट थी। | Borrowed passthrough materials अलग set में; केवल स्वामित्व वाले converted materials cleanup में destroy होते हैं। | Material identity, native lifetime, unchanged source bytes और teardown gates। |
| Adaptive governor का नियमित sample लेना diagnostic export की अनुमति पर निर्भर था। | पहले से allocated numeric buffer में governor sampling स्वतंत्र; export की admission अलग रहती है। | `AarisMobileRuntime.cs`; sampling/export contracts और वास्तविक production-body tests। |
| अलग matches के asynchronous diagnostic rotate/append jobs गलत क्रम में चल सकते थे। | साझा ordered worker queue, owner-scoped failures; main thread पर disk write completion का wait नहीं। | `AarisMobileRuntime.cs`; queue-order/lifecycle regressions। यह telemetry correctness fix है, अपने-आप FPS वृद्धि का दावा नहीं। |
| पहली drive पर clip तैयार न हो तो engine binding बाद में नहीं जुड़ती थी; नष्ट native source पर flyover Stop असुरक्षित था। | केवल missing binding का retry; बज रहे engine या start cue को दोबारा शुरू नहीं करता; destroyed Unity object की जाँच। | `AarisAudioDirector.cs`; native deferred-audio suite में 20 PASS checks। |
| Cancel हुए owning FRAG touch का PointerUp अभी भी commit कर सकता था। | Cancellation release से पहले action state को बंद करती है। | `AarisBattleActions.cs`, `AarisOfflineTacticalHUD.cs`; input edit/play और negative contracts। |
| Pause/disabled player में नया movement/stance input जमा हो सकता था; restart के बाद static aim scratch references बच सकते थे। | Suspended अवस्थाओं में नई action admission बंद; release/clear स्वीकार; director teardown पर scratch references साफ। | `AarisThirdPersonPlayer.cs`, `AarisOfflineBRDirector.cs`; native action और तीन वास्तविक restart transitions। |

यहाँ `GetComponent`, LINQ, allocations या `Instantiate` की हर उपस्थिति हटाने का लक्ष्य नहीं रखा गया। Setup, pool warmup और teardown के वैध काम को hot loop समझकर हटाना व्यवहार बिगाड़ सकता है। बदले गए paths में readiness, ownership, ordering और measured work को लक्ष्य बनाया गया। बिना प्रमाण के पूरे vehicle system को pool में बदलने, mesh data फिर से बनाने या collisions बंद करने जैसी बड़ी अदला-बदली नहीं की गई।

## 3. स्टटर और performance की वास्तविक तस्वीर

### 3.1 Adreno 610 का मौजूदा 30 FPS लक्ष्य

`AarisMobileRuntime.Awake` Adreno 610 के लिए `Application.targetFrameRate = 30` लागू करता है। इसलिए लगभग **33.3 ms का सामान्य प्रस्तुत-frame अंतराल** इस device policy का अपेक्षित परिणाम है। हर पूरे frame के `>20 ms` होने को स्वतः stutter कहना इस configuration में सही नहीं होगा।

जाँच में तीन अलग चीजें चाहिए: CPU में असली काम का spike, GPU का समय, और pacing/wait सहित कुल frame interval। फोन पर 30 FPS बनाए रखते हुए लगातार target से ऊपर जाने वाले frames, जैसे >50 ms और >100 ms, तथा CPU के >20 ms bursts अलग गिनने होंगे। इस audit ने बिना device प्रमाण के target को 60 FPS नहीं किया।

### 3.2 Vehicle readiness: सही होने का प्रमाण और समय का प्रमाण अलग

Baseline के Hatchback/SUV/GT/Utility Build में क्रमशः **11 / 15 / 4 / 11 authored materials की synchronous conversions** दर्ज हुईं। Candidate में Build के अंदर ये चारों counts **0** हुए और चारों अधूरी तैयारी वाली attempts रोकी गईं। यह readiness race और conversion के गलत phase में होने का ठोस सुधार है। इससे पूरी गाड़ी बनाना allocation-free या zero-cost नहीं हो जाता: cabin/glass/caliper/contact जैसे runtime हिस्से अब भी native objects बना सकते हैं।

Canonical `7be322d…` runtime की **C–B–B–C** क्रम में चार अलग Editor processes वाली repeated जाँच पूरी हुई। हर process में प्रति model 13 warm constructions थीं; प्रत्येक revision/model के लिए **26 samples** मिले। पहले सभी 58 canonical publication inputs hash से जाँचे गए; उसके बाद दोनों revisions में वही स्पष्ट QA instrumentation लगाया गया, जिसने प्रति model 12 अतिरिक्त warm builds जोड़े। Candidate के आठ runtime files `7be…` से और baseline के वही आठ substitutions `28461cd…` से hash-matched थे। इसलिए यह canonical runtime की controlled comparison है; पूरे 58-file fixture को बिना QA बदलाव वाला commit नहीं कहा गया। पूरे run में एक-second process observation को कोई दूसरी Unity नहीं दिखी; इससे दूसरे host workloads की पूर्ण अनुपस्थिति सिद्ध नहीं होती। सभी native result, error-latch, material ownership और Play Mode exit gates पास हुए तथा 59 temporary source/preference paths बहाल हुए।

| वाहन | Baseline warm P50 ms | Candidate warm P50 ms | Baseline P95 ms | Candidate P95 ms | Baseline Max ms | Candidate Max ms |
|---|---:|---:|---:|---:|---:|---:|
| Hatchback | 1.4839 | 1.3858 | 1.7146 | 1.5566 | 1.7173 | 1.5813 |
| SUV | 1.4921 | 1.4522 | 1.7630 | 2.0731 | 2.1569 | 2.1513 |
| GT | 1.4388 | 1.5536 | 1.7445 | 1.7581 | 1.7752 | 2.3405 |
| Utility | 1.4530 | 1.3812 | 1.7420 | 1.5719 | 1.7978 | 1.7701 |

Percentiles nearest-rank विधि से निकले; केवल 26 observations होने पर P99, Max के बराबर है। Hatchback और Utility का median बेहतर था। SUV का mean लगभग बराबर रहा (1.5392 → 1.5409 ms), लेकिन P95 खराब था। **GT का median +0.1148 ms और mean +0.0913 ms बढ़ा**; दोनों candidate processes के अलग medians भी दोनों baseline medians से ऊपर थे। इसलिए इसे केवल noise कहकर खारिज नहीं किया गया।

दो candidate cold Hatchback Builds 39.7338 और 40.7960 ms थे; baseline के 50.4882 और 50.1420 ms। SUV/GT/Utility के candidate cold ranges क्रमशः 2.0619–2.0803 / 2.1443–2.1745 / 1.9579–1.9678 ms थे, baseline में 3.2258–3.4468 / 2.7359–2.8987 / 3.0263–3.2886 ms। नीचे दी गई rejected pre-call और JIT-history सीमा इन cold numbers पर भी लागू है।

Candidate में नई stage timing की नौ calls थीं; baseline में वे नहीं थीं। ये उस canonical candidate में `UNITY_EDITOR || DEVELOPMENT_BUILD` के भीतर सक्रिय थीं; पुराना overall Build profiler scope दोनों revisions में पहले से था। इसलिए stage instrumentation को अलग करने के लिए केवल इन नौ callsites की नियंत्रित diagnostic ablation माँगी गई, readiness या gameplay rules बदले बिना। **उस निष्कर्ष को नीचे दर्ज किया गया है।**

दूसरे **C(no-nine-timers)–B–B–C(no-nine-timers)** ब्लॉक में भी प्रत्येक revision/model के 26 warm constructions लिए गए:

| वाहन | Baseline P50 ms | Diagnostic candidate P50 ms | Baseline P95 ms | Diagnostic candidate P95 ms | Baseline Max ms | Diagnostic candidate Max ms |
|---|---:|---:|---:|---:|---:|---:|
| Hatchback | 1.4066 | 1.3520 | 1.6655 | 1.6135 | 1.8276 | 1.9514 |
| SUV | 1.4790 | 1.5095 | 2.0729 | 2.2211 | 2.5786 | 2.3945 |
| GT | 1.4550 | 1.4422 | 2.2672 | 1.8173 | 2.2770 | 2.1253 |
| Utility | 1.4386 | 1.3660 | 1.6817 | 2.1751 | 1.6940 | 2.3762 |

**इस diagnostic ब्लॉक में GT का पिछला median नुकसान नहीं दिखा; canonical 7be की मूल observation इससे मिटती नहीं है।** दूसरे ब्लॉक में baseline के अपने GT process medians 1.4314 और 1.6689 ms थे, candidate के 1.4607 और 1.4180 ms। इस variability से पूरे पहले +0.1148 ms को timers का खर्च नहीं कहा जा सकता। SUV का median +0.0305 ms और P95 +0.1482 ms बढ़ा, जबकि mean/Max घटे। Utility का median घटा, पर P95 +0.4934 ms और Max +0.6822 ms बढ़े। Hatchback का median/P95 बेहतर था, Max बढ़ा। इसलिए uniform speedup या सभी tail regressions समाप्त होने का दावा नहीं है।

इस diagnostic प्रयोग में केवल नौ call lines हटाई गई थीं; बाकी सात runtime files, readiness/cache ordering तथा पुराने overall profiler scopes समान थे। चारों processes के fleet, ownership, error/exit और restoration gates पास हुए। 208 warm builds—104 baseline और 104 candidate—में converted/native-material delta शून्य था, लेकिन allocation calibration फिर unavailable थी। यह दोनों revisions का warm-cache/ownership प्रमाण है; candidate की readiness का विशेष लाभ cold/preparation race वाली अलग जाँच में है। सभी 59 original entries की bytes, mode और existence पूरी तरह बहाल हुईं; original/final manifest SHA दोनों `f00924cf51f5a1379e9be6699868823e35af002df79448b6f96a3c5b46636545` हैं। Result SHA `583852dc05a69fcf071d48827fa99cd61a01a16a755fa4c1ef1fa7a6746061d6`; folder `/tmp/aaris-forensic-continuation-20261206/material-repeat-isolated-search-no9timers`। Stage array के उस प्रयोग के zero values का अर्थ **timing बंद** था, zero-cost stage नहीं।

प्रस्तावित अंतिम World source में इस instrumentation को सीमित तरीके से **opt-in** किया गया है: `AARIS_VEHICLE_BUILD_STAGE_TIMINGS` explicitly define करने पर ही detailed stage fields, helper का timing body और caller के timer callsites सक्रिय होते हैं। Default compilation में helper की खाली declaration रह सकती है; timing fields और Build से उसके calls नहीं रहते। सामान्य Editor/development build में पुराने overall Build/Reuse/Preparation profiler markers रहते हैं और नौ अतिरिक्त stage-timer calls compile नहीं होतीं। Material QA में field न मिले तो stage measurements unavailable रहती हैं। Gameplay Build method की source body, admission/readiness checks, cache क्रम और visuals नहीं बदले गए। इस refinement का उद्देश्य अनावश्यक default diagnostic काम हटाना है; यह GT के पूरे पहले अंतर का causal दावा नहीं है। ऊपर की no-nine-calls ablation table अंतिम opt-in SHA `e582…` का नया performance benchmark नहीं है। उस final source का अब तक मिला native positive चरण functional और default-IL जाँच है; उसके timings से नया A/B speedup नहीं निकाला गया।

प्रस्तावित World source SHA `e58264e00712c9d961e1621580c7ab21d8ae4a00d972e43b251d81eb3ec27876`। उसी source पर native startup runner ने positive चरण का exit 0 स्वीकार किया। उस चरण में timing field की अनुपस्थिति और decoded `Build` IL में `MarkVehicleBuildStage` के zero calls/references आवश्यक predicates थे। विस्तृत raw proof और पूरे दो-चरण run की final restoration अभी terminal delivery लौटने पर पढ़नी हैं; इसलिए इसे पूरे final candidate का पूर्ण PASS नहीं कहा गया।

Canonical instrumented C–B–B–C gate का output `/tmp/aaris-forensic-continuation-20261206/material-repeat-isolated-search` है। Unity Search का startup indexing केवल उस temporary benchmark project में रोका गया था; native preference-value proof और original bytes/mode restoration जाँचे गए। यह performance sampling को Editor के ज्ञात Search/Play Mode startup race से अलग करता है; स्थायी QA startup correction का अलग indexing-enabled परीक्षण नीचे है।

पुराने single-sample A/B को संदर्भ के लिए सुरक्षित रखा गया है:

| वाहन | Baseline cold Build ms | पुराने candidate cold Build ms | Baseline warm ms | पुराने candidate warm ms |
|---|---:|---:|---:|---:|
| Hatchback | 55.8612 | 40.4681 | 1.8529 | 1.4195 |
| SUV | 3.9279 | 2.1434 | 1.8678 | 1.5870 |
| GT | 2.9549 | 2.0959 | 1.8999 | 1.5971 |
| Utility | 3.2701 | 1.9762 | 1.6575 | 2.3069 |

Candidate ने इसके पहले 3.4611 ms की एक refused Build attempt भी की थी; baseline में वैसी rejected pre-call नहीं थी। इसलिए cold timings की JIT/call history बिल्कुल समान नहीं है। Deferred preparation काम को Build से बाहर और कई frames में बाँटती है; काम गायब नहीं हो जाता।

इनमें Utility का एक warm sample **0.6494 ms खराब** था; उसे छिपाया नहीं गया। एक sample को स्थायी regression या केवल noise घोषित करने के बजाय ऊपर canonical runtime की repeated measurement ली गई। पुराने candidate VehicleWorld का SHA `d529a066…` था; canonical `7be…` World का SHA `041bfd9c…` है। इन दो पुराने variants के बीच अंतर केवल Editor/development profiler marker की scope है, release conversion व्यवहार समान है; फिर भी पुराने समय को final-head समय का नाम नहीं दिया गया।

“Cold” का अर्थ factory conversion cache खाली होना है, cold disk, पहली OS file read या cold GPU pipeline नहीं। “Warm” का अर्थ cached materials के साथ फिर एक नई rig बनाना है, existing pooled rig का reuse नहीं। Factory stopwatch से import और अन्य frame work अपने-आप शामिल नहीं होते। Fixture में retained 4KB allocation की calibration विश्वसनीय नहीं रही, इसलिए `allocatedBytes = -1` **अनुपलब्ध माप** है; इसे 0 bytes/frame नहीं माना गया।

### 3.3 बचा हुआ पहला Editor Build hitch

ऐतिहासिक CPU trace में पहला Hatchback Build **43.6292 ms** था। उसके भीतर exact `Mono.JIT` descendant intervals का overlap हटाकर union **35.4540 ms**, यानी लगभग **81.3%**, था। 292 JIT samples देखे गए। शेष interval **8.1752 ms** था। यह remainder Android के लिए अनुमानित frame time नहीं है। उस trace का source hash `6473204b…` था और वह final acceptance run नहीं था।

पुराने candidate stage measurement में लगभग 40.47 ms Build के अंदर native clone + initial component collection 1.62 ms था; Rigidbody/WheelColliders + cosmetic axle binding लगभग 10.80 ms, glazing/cabin 7.59 ms, lights + tyre traces + exhaust + wear 5.66 ms और अन्य binding/bounds/contact काम भी शामिल था। इसलिए पूरे hitch को `Instantiate` या imported mesh पढ़ने का नाम देना गलत होता। Reviewed path `sharedMesh.bounds`/`vertexCount` पढ़ता है; उस जगह imported vertices की प्रति-frame copy का प्रमाण नहीं मिला।

[Unity के Mono दस्तावेज़](https://docs.unity.com/en-us/engine/6000.3/manual/programming-environment/scripting-backends/mono) JIT व्यवहार बताते हैं; [scripting backend परिचय](https://docs.unity.com/en-us/engine/6000.3/manual/programming-environment/scripting-backends/intro) IL2CPP के AOT अंतर का संदर्भ है। Editor के इस first-use खर्च को फोन पर वही खर्च मानना उचित नहीं। साथ ही, इन तथ्यों से phone पर first-spawn hitch अनुपस्थित भी सिद्ध नहीं होता; native objects, uploads, shaders और physics registration वहाँ अलग माप माँगते हैं।

### 3.4 सड़क वाला टेस्ट: पुराने FAIL और नया निष्कर्ष

पहले के paired road runs को PASS या Before/After performance तुलना में शामिल नहीं किया गया। दोनों लगभग 325 m चलने के बाद Freight gate के तीखे मोड़ पर `PHYSICAL_DRIVE_STALLED_NO_ROAD_PROGRESS` से रुके थे; baseline SUV और candidate Utility भी एक ही वाहन नहीं थे। नए controller का पहला v5 प्रयास भी असफल रहा। उस v5 में सड़क की क्षैतिज सीमा के भीतर रहते हुए धीमी आगे-पीछे गति देखी गई; अंतिम retained chassis contact लगभग 37 सेकंड पुराना था। इससे उस स्थान पर नया production collision blocker साबित नहीं हुआ।

Source review में QA steering के स्थिर 2.7 m wheelbase/28° अनुमान वास्तविक वाहन rig और गति के साथ बदलती production steering authority से मेल नहीं खाते थे। तीखे मोड़ के लिए जोड़ा गया धीमा guide controller भी acceleration को 0.35 पर सीमित कर रहा था और उसका 0.03 hold input production motor की 0.08 idle deadzone में आता था। मोड़ पर वास्तविक गति होने के बावजूद केवल authored waypoint बदलने पर निर्भर watchdog प्रगति नहीं देखता था। सुधार Editor QA में सीमित हैं: fitted wheelbase/rear axle के आधार पर steering, body-clear turn guide, वास्तविक signed speed के साथ 0.9 acceleration/0.15 hold, और guide पर कम-से-कम 3 m नया rear-axle projection तथा 3 m वास्तविक travel होने पर वही 30 सेकंड deadline आगे बढ़ाना। इससे authored-road progress या corner-pass flag नहीं बढ़ता। Production motor, सड़क चौड़ाई, collision filters और gameplay physics में इस कारण कोई बदलाव नहीं किया गया।

#### स्वीकृत v6 run

`resume-road002-full-closure-v6` ने Unity **6000.3.26f1 Linux Editor, batchmode, Null graphics** में native exit **0**, timeout **false** और `RESULT=PASS` दिया। Production runtime आधार `7be322db76c970a2b89ed70ebe5805d7893dfc02` था; चार स्पष्ट Editor-only QA overlays अलग hashes के साथ दर्ज हैं। सड़क के `road-002` spawn-point filter ने उस random plan का वास्तविक **GT, 1,160 kg** चुना; वाहन प्रकार या spawn plan को बदला नहीं गया।

| जाँच | देखा गया परिणाम |
| --- | ---: |
| Native driving samples | 15,197 |
| Sampled driving अवधि | 253.264975 s |
| वास्तविक travel | 2,049.64941 m |
| Authored-route progress | 2,227.86548 m |
| सबसे बड़ा consecutive XZ position step | 0.223532 m |
| Corner 57 / 196 | दोनों started और passed |
| दोनों corners के measured body rows | 1,157 / 988 |
| सबसे कम sampled horizontal body-corridor clearance | 1.443847 m |
| स्वतंत्र रूप से जाँचे watchdog resets | 12; गलत reset 0 |
| पूर्ण log में exception/compiler/assert/fatal matches | 0 |
| साथ चलती दूसरी Unity process | observer ने कोई नहीं देखी |

सभी 12 watchdog resets के raw CSV rows में कम-से-कम 3 m नए वास्तविक arc projection और 3 m physical travel मिले। Sample order के कारण input/projection counters पिछले driver tick के हैं; स्वतंत्र जाँच ने इसी एक-row lag को ध्यान में रखा। Recorded corner projections में पीछे जाने वाले samples नहीं मिले। यह evidence इस run में jitter के कारण बार-बार timeout reset होने का समर्थन नहीं करता; इसे हर संभव pathological motion का गणितीय प्रमाण नहीं माना गया।

छह दर्ज parked vehicles के passing checks PASS हुए। `road-022` SUV के सामने न्यूनतम projected passing gap **1.35455966 m** था, जो मूल **0.55 m** gate से अधिक है। मूल width gate **4 m half-width + 0.25 m tolerance** वही रहा। `road-014` का अधिकतम projected road extent **4.196806 m** था—इसलिए रिपोर्ट पूरे traversal में हर body point के 4.000 m के भीतर होने का दावा नहीं करती। Corner checks में प्रति sample 18 transformed body points जाँचे गए; यह continuous mesh containment का प्रमाण नहीं है।

#### इस run की frame observations

| माप | P50 | P95 | P99 | Max |
| --- | ---: | ---: | ---: | ---: |
| Wall frame ms | 16.6670647 | 16.73597 | 16.7632713 | 287.2492 |
| Main Thread recorder ms | 16.664928 | 16.717786 | 16.743945 | 21.541053 |
| GC recorder bytes / sampled frame | 0 | 698 | 2,914 | 59,152 |

GC recorder का mean **235.7078 bytes / sampled frame** था। यह Editor, QA sampling, contact diagnostics और event bookkeeping सहित run है; zero-allocation gameplay का दावा नहीं है। सबसे बड़ा wall sample पहला driving sample था, जब bounded corner planning/setup का समय capture में आ सकता है; उसी sample का Main Thread recorder लगभग **11.159 ms** था। इसलिए **287.2492 ms** को production gameplay का सिद्ध regression या Android GPU spike नहीं कहा जा सकता। Main Thread में Editor pacing waits आ सकते हैं। Null graphics के draw-call/SetPass शून्य वास्तविक Adreno 610 rendering cost नहीं बताते।

यह run GT के साथ सड़क मार्ग, दोनों कठिन corners, parked-vehicle passing और वास्तविक native movement का functional प्रमाण है। इसे पुराने अलग-वाहन असफल runs के विरुद्ध FPS सुधार, हर SUV/Utility के लिए प्रमाण, 15–30 मिनट thermal test या Snapdragon 680 / Adreno 610 device result के रूप में प्रस्तुत नहीं किया गया।

#### Evidence पहचान

- Road QA source SHA256: `cff521df472ebe64fbecac28efc5fceb54df8b1203f81dc00d41a33f4dab2862`
- Native `result.txt` SHA256: `ff36c50f173d47eaade5a1d082287fb1c1ce0881e1861c19d35a4fd540f3c8c9`
- पूर्ण `frames.csv` SHA256: `c27c2c17ecbccfb39440d40c806e6b0a317a772df282064d9e81ab20e90510f1`
- पूर्ण `editor.log` SHA256: `32ae780f3729ebbd4387a120b7c60d68b466202f2b1657e96347573ef8cd6d09`
- Native folder: `/tmp/aaris-forensic-20261206/resume-road002-full-closure-v6`
- स्वतंत्र CSV/reset/log जाँच: `/tmp/pr141-audit/v6-final-review/{independent-metrics.json,watchdog-events.json,log-errors.json}`

पुराने stalled runs में अंतिम 10 seconds में SUV लगभग 0.057 m और Utility लगभग 0.102 m ही चलीं; four grounded wheels, forward throttle और brake=0 के साथ wheel-spin था। इनमें केवल 2/13 authored detail scenes देखे गए; पूरे map की coverage नहीं थी। Baseline approach में 20.0114 और 20.9989 ms के दो main-thread spikes थे, पर सम्बंधित streaming marker values `-1` थीं। **Marker अनुपलब्ध होना streaming निर्दोष होने का प्रमाण नहीं है।** इन दो पुराने spikes का पूर्ण attribution नहीं मिला।

### 3.5 Headless combat observations

नीचे पुराने clean-import reports के raw CSV से nearest-rank percentiles दोबारा निकाले गए हैं। ये paced Linux Editor/Null renderer के अवलोकन हैं, फोन की before/after तुलना नहीं।

| Scenario | Frames | Frame P50 ms | P95 ms | P99 ms | Max ms | Mean GC bytes/frame | Max GC bytes/frame |
|---|---:|---:|---:|---:|---:|---:|---:|
| 20-second final-zone capture | 1,200 | 16.6661 | 16.7303 | 16.7639 | 17.7033 | 9,340.06 | 33,977 |
| 60-second, 100-spawned-rival soak | 3,520 | 16.6666 | 16.7362 | 16.7667 | 17.9093 | 771.60 | 112,356 |

Final-zone capture में 100 living native receivers, छह real grenade detonations और दो valid gloo walls थे। Moving authored vehicle ने 28.4554 m travel किया और 407 frames में movement तथा combat का overlap मिला। Walls, population/zone setup, car construction और boarding capture से पहले हुए; उनके खर्च इस table में छिपाकर “zero-cost spawn” नहीं कहा गया। High health, accelerated population और एक vehicle setup relocation घोषित fixture conditions हैं।

60-second soak में 100 spawned का अर्थ 100 लगातार पास में लड़ते full rigs नहीं है: अंत में 52 alive थे, peak nearby 12 और visible rigs 6 थे। अलग final-zone fixture ने 100 active native bodies वाला case चलाया। किसी Null-renderer capture से 100 full rigs का GPU rendering budget स्थापित नहीं होता।

Final exact-source V4 moving-car scenario ने 145 checks पास किए; उसी अवधि में एक अलग native test overlap हुआ था। इसलिए वह **functional acceptance** है, isolated performance benchmark नहीं। उसके समय को ऊपर पुराने raw CSV की table में प्रतिस्थापित नहीं किया गया।

बाद का अलग **SUV contact v5** scenario भी पास हुआ: 20.00003 seconds में 1,200 frames, 100 alive/inside native receivers, छह thrown/detonated/retired grenades, दो walls, 26.514431 m वास्तविक travel, 964 moving frames और 408 full-overlap frames। इसमें 104 वास्तविक target `ControllerColliderHit`, 10 body-enter और 177 body-stay callbacks दर्ज हुए; कोई diagnostic frame/contact drop नहीं हुआ। 100/100 controllers capture और end दोनों पर मौजूद, active और observation योग्य थे। सभी 101 जोड़े गए owned probes हटे और driver/body/motor/wheel/state restoration पास हुई। सभी probes owned थे; borrowed-probe preservation का रास्ता इस native run में exercise नहीं हुआ, उसका source review अलग है। एक setup relocation तथा callback/चार wheel-ground reads का अतिरिक्त diagnostic खर्च घोषित है; इस run से performance A/B नहीं निकाला गया।

SUV run में full-log errors शून्य और एक-second observer को दूसरी Unity नहीं मिली। Original final-zone evidence SHA `f1115c3ba338a460595ea0bef11343973c3579de7c160db9743061c21f3fd6af`; contact sidecar SHA `05751d86dc9a302c474b14026905ac0baa4ccfd47ae06f462b159b8f01fed3aa`। Folder `/tmp/aaris-forensic-20261206/resume-final-zone-suv-contact-v5` है।

इन CSV का स्रोत `/tmp/aaris-forensic-resume-o40dov35/fresh-native` के `zone` और `combat` output समूह हैं; पुराने fixture में ज्ञात VehicleWorld profiler-scope अंतर था। Exact V4 functional receipt अलग है।

Raw CSV SHA-256: final-zone `30df98b08e903a5db63a5186f4622bea86ce111c6e45531fe9e952caaf301bca`; soak `d4812a6dd7fec527460752244e5e2b75f5477355165c601bf3f26ef30ff8ccec`। ये numbers zero GC का समर्थन नहीं करते। केवल एक अलग, सीमित sound-publication hot path के 10,000 warmed calls ने zero managed allocation दिखाया; वह पूरे game loop का परिणाम नहीं है।

## 4. GPU, Android, PhysX, UI और imported assets की समीक्षा

### 4.1. Adaptive resolution: serialized false और दो Editor warnings का कारण

स्रोत का default adaptiveAndroidResolution=true और minimumAndroidRenderScale=.84 है, लेकिन वास्तविक scene में:

- Assets/TerrainDemoScene_URP/Scenes/TerrainDemoScene.unity:44509 — adaptiveAndroidResolution: 0
- उसी फाइल:44510 — minimumAndroidRenderScale: 0.84

Codespace की वास्तविक scene सामग्री का exact7be Git सामग्री से पूर्ण मिलान हुआ। इसलिए **इस saved scene में adaptive resolution बंद है**; C# का initializer serialized false को नहीं बदलता। URP का saved renderScale=1 इस configured world के लिए सही प्रारंभिक नीति है।

दो unused serialized-field warnings को runtime bug कहना गलत होगा। adaptiveAndroidResolution और minimumAndroidRenderScale fields सामान्य class में घोषित हैं; उनके उपभोक्ता TuneAndroidResolution और Android governor का code **UNITY_ANDROID && !UNITY_EDITOR** के अंदर है। Linux Editor compilation में Android consumers बाहर रह जाते हैं। यह compile-condition अंतर है।

यदि भविष्य में इस विकल्प को जानबूझकर चालू किया जाए, मौजूद governor GPU evidence पर दो लगातार धीमी windows के बाद scale .05 घटाता है; CPU-bound/mixed evidence पर ऐसा नहीं करता। Reliable GPU timer न हो तो तीन धीमी windows और कम-से-कम originalScale × .92 का floor रखता है। चार स्थिर windows पर .025 recovery करता है। अभी saved scene का false guard इसे रोकता है।

**स्वतंत्र controls:** ConfigureAndroidQuality:415–510 adaptive resolution बंद होने पर भी MSAA/shadow/mip/IO budgets लागू करता है। इसलिए “adaptive off ⇒ सभी Android optimizations off” भी गलत है।

### 4.2. वास्तविक URP और Android settings

URP asset: Assets/TerrainDemoScene_URP/Settings/URP/URP-HighQuality Pipeline Asset.asset। वास्तविक bytes का SHA-256 **622b33bd4dbe3c2ef1519098b0ba4f6046a14fd2b22cba8f98758b8b6f2eab4d** exact-head LFS pointer से मिलता है।

| सेटिंग | Saved asset | पहचाने गए 4–6 GB Adreno 610 पर मौजूदा runtime policy |
|---|---:|---:|
| Render scale | 1 | मुख्य scene में adaptive बंद |
| MSAA | 4 | अधिकतम 2 |
| Shadow cascades | 4 | अधिकतम 2 |
| Shadow distance | 1000 m | अधिकतम 120 m |
| Main shadow atlas | 4096 | इस quality method में नहीं घटाया जाता |
| Streaming mip memory budget | 384 MB | अधिकतम 224 MB |
| Concurrent mip file requests | 16 | अधिकतम 8 |
| HDR / depth texture / opaque texture | enabled | इस method में बंद नहीं |
| SRP Batcher | enabled | actual batching अलग से मापना है |

सिर्फ QualitySettings.shadowDistance=100 पढ़कर active URP को 100 m मानना गलत होता। MobileRuntime.OnDestroy:1283–1333 केवल अपने अभी भी लागू बदलाव restore करता है; दूसरे controller का बाद में किया गया परिवर्तन नहीं मिटाता।

**Android build entry point:** AarisExplorerBuild.cs:69–88 IL2CPP, ARMv7|ARM64, min SDK26, target SDK33 और **OpenGLES3-only** API सूची सेट करता है। Serialized PlayerSettings में ARM64 होने के बावजूद build method दो architectures चुनता है। Incremental GC और Android graphics multithreading enabled हैं। Vulkan shader compiler pass, Vulkan runtime/device pass के बराबर नहीं है।

### 4.3. Physics और moving colliders

ProjectSettings/DynamicsManager.asset में autoSyncTransforms=0, reuseCollisionCallbacks=1, solver iterations 6 और velocity iterations 1 हैं। TimeManager का fixed step लगभग .02 s है। Budget Android में MobileRuntime अधिकतम catch-up window को छह fixed steps तक सीमित करता है; सामान्य fixed frequency नहीं बदलता।

**Layer matrix:** serialized matrix सभी layer pairs को contact करने देती है। इसे देखकर layer2 को अंधाधुंध बंद करना गलत होगा:

- AarisRivalHitReceiver.cs:30–160 मूल CharacterController को physical contact authority रखता है।
- सक्रिय query receiver के दौरान मूल CCT को IgnoreRaycast layer2 पर रखा जाता है, ताकि पुरानी query silhouette छिपे, पर physical contacts बने रहें।
- companion CapsuleCollider के पास kinematic Rigidbody है; excludeLayers=-1 और layerOverridePriority=1 इसे contacts से बाहर रखते हैं।
- receiver native Rigidbody.position/rotation publish करता है; global Physics.SyncTransforms या bare moving-static collider पर निर्भर नहीं है।
- deactivate होने पर मूल layer वापस लगती है।

AarisVehicleMotor.cs:12,448–460 Rigidbody require करता है और Interpolate/ContinuousDynamic सेट करता है। AarisOfflineFragGrenade.cs:117–190 भी वास्तविक Rigidbody/ContinuousDynamic इस्तेमाल करता है और pooled body की kinematic अवस्था वापसी पर reset करता है।

AarisNearbyColliders.cs में Android indexing 96 items/2 ms, release 12 updates/1 ms और deactivation 1.5 ms के guards हैं। Forced startup/teleport refresh ही Physics.SyncTransforms करता है। ये admission/time-slicing budgets हैं; किसी अकेले महंगे native integration operation को बीच में रोकने की गारंटी नहीं।

यह जाँच खास महत्वपूर्ण moving paths की है; हर third-party/dynamically loaded object के collider व्यवहार की सार्वभौमिक गारंटी नहीं।

### 4.4. UI Canvas और hot paths

वास्तविक source में Battle, Weapon, Tactical, CombatFeedback और Vehicle के अलग canvases हैं। Battle joystick के दो graphics का अलग child Canvas है (AarisBattleHUD.cs:66–101)।

- Joystick की position/size केवल बदलने पर लिखी जाती है (:168–188)।
- Vehicle speed UI 8 Hz पर चलता है; integer speed/direction/condition बदलने पर ही string और Text अपडेट होते हैं (AarisVehicleHUD.cs:341–389)।
- Weapon ammo/reload और nearby-pickup hint के display values cached हैं (AarisWeaponHUD.cs:319–329,397–405)।
- Tactical medkit/helmet/vest/wall/grenade labels value-change guards से अपडेट होते हैं (AarisOfflineTacticalHUD.cs:254–325)।
- स्थिर resolution पर safe-area polling .4 s पर सीमित है।
- CombatFeedback damage numbers pooled हैं और active होने पर ही चलाए जाते हैं।

AarisWorld/Scripts scan में ForceUpdateCanvases, LayoutRebuilder, SetAllDirty, SetVerticesDirty या CanvasUpdateRegistry का कोई direct call नहीं मिला। यह obvious unconditional rebuild-patterns के विरुद्ध प्रमाण है; actual Canvas.BuildBatch duration, draw calls और fill-rate का प्रमाण नहीं।

### 4.5. Texture/audio imports: वास्तविक गिनती और सीमा

Exact Git tree में पहचाने गए image formats के **522 importer metadata** पढ़े गए। यह generated TerrainData/native texture objects या player में वास्तव में resident textures की गिनती नहीं है।

| Metadata | गिनती |
|---|---:|
| isReadable=0 | 520 |
| isReadable=1 | 1 |
| isReadable unspecified | 1 |
| Mipmaps enabled / disabled | 473 / 49 |
| Streaming mipmaps enabled / disabled / unspecified | 383 / 107 / 32 |
| Android platform block present / absent | 209 / 313 |
| Android override enabled / disabled | 206 / 3 |
| Android block में textureCompression=1 | 209 |
| Explicit uncompressed Android override | 0 |

एक readable import Assets/TerrainDemoScene_URP/Settings/Noise/3DFractal_Noise_01.tga है। Android block अनुपस्थित होने का अर्थ uncompressed texture नहीं है; default import settings लागू हो सकती हैं। तीन Android blocks में maxTextureSize8192 लिखा है; maximum setting से actual 8K dimensions या runtime residency सिद्ध नहीं होती। Reachability, override और native-imported format साथ देखना होगा।

**49 audio imports:** सभी में forceToMono=1, preloadAudioData=1 और loadInBackground=0 हैं। Serialized loadType0:46, loadType1:3; compressionFormat1:18,2:28,0:3। ये flags actual loaded PCM bytes/decode cost नहीं मापते।

AarisAudioDirector.cs:264–317 Android base cues को एक-एक Resources.LoadAsync तथा अगली request से पहले frame boundary के साथ load करता है; optional Foley shared work gate से आता है। Voice array 16: local 6, world 8 और world-footstep 2। Project AudioManager real voices 32, virtual 512, DSP buffer 1024 और output sample rate 48000 रखता है। सिर्फ preload flag देखकर सभी छोटे gameplay cues को streaming में बदलना उचित नहीं।

#### Material/mesh ownership

Runtime source के .material/.materials/.mesh scan में छह hits मिले; वे custom fields या UI Graphic.material setter थे, Renderer.material/Renderer.materials अथवा MeshFilter.mesh के implicit-clone getter नहीं। फिर भी explicit runtime Mesh/Material allocations मौजूद हैं।

Independently read cleanup:

- AarisOwnedMeshCleanup.cs:15–29 अपने procedural meshes को track/destroy करता है।
- AarisVehicleWorld.cs:3255–3280 converted material copies deduplicate करके destroy करता है; authored passthrough references अलग रखता है; cabin meshes भी destroy होते हैं।
- Indexed combat impact, falling leaves और trajectory paths में owned material/mesh teardown है।

यह targeted ownership जाँच है, हर static cache के leak-free होने का दावा नहीं। Existing three-restart native report अलग memory evidence देता है।

### 4.6. Bot scheduler और animation budget

AarisOfflineBRDirector.cs:318–370 dormant rivals का deadline heap चलाता है। Constrained device पर पहले कम-से-कम 8 due entries के बाद 1 ms या 32 processed entries पर yield होता है; active combat अलग रहता है।

- Logical spawn admission budget reject होने पर spawn slot consume नहीं करता; retry .12 s बाद (:913–925)।
- Spawn attempts .17 s spacing पर हैं (:849–868)।
- Detail 155 m, physical-return 145 m, far visual 485 m (:3510–3528)।
- महंगा rig 105 m के अंदर, और 55 m के अंदर अथवा camera-relevant होने पर build होता है (:4489–4529)।
- दूर/off-camera rig का graph रुकता है; 190 m के बाहर 5 s रहने पर rig retirement होता है।
- Retired passive-rig pool 3–6 GB पर 1 और ≥6144 MB पर 2; low-memory पर optional cache बंद।
- दिख रहे active rig का animation प्रति-frame चलता है; केवल unchanged mixer writes बचती हैं (:5192–5200)।

इसलिए 100 logical/native bot bodies का headless pass, 100 एक-साथ दिखाई देने वाले full humanoid rigs के GPU/animation खर्च का प्रमाण नहीं है। Final-zone के actual rendered crowd को फोन पर फिर मापना होगा।

### 4.7. Native reference cross-check

Static समीक्षा को उसी fresh-native asset-reference run से मिलाया गया जिसका पूरा विवरण §5.5 में है। वह अलग दूसरा asset test नहीं है। उस report का Null graphics mode texture residency, pixel appearance या actual GPU support स्थापित नहीं करता।

### 4.8. बिना GPU प्रमाण के settings क्यों नहीं बदली गईं

HDR/opaque/depth passes, 4096 shadow atlas, foliage/glass/VFX overdraw, dense skinned crowd तथा actual texture residency के लिए Null renderer से लागत नहीं मिली। Metadata में default-platform import या streaming-disabled होना अपने-आप leak अथवा lag का प्रमाण नहीं है। इन पर दृश्य गुणवत्ता बदलने से पहले §8 की device measurements आवश्यक हैं। इस review में नया सिद्ध production blocker नहीं मिला।

### 4.9 Shader cross-compilation

Fleet shader के **40 GLES3x + 40 Vulkan programs** के वास्तविक binaries को recorded size और SHA-256 से स्वतंत्र रूप से मिलाया गया; compiler/import errors तथा warnings शून्य थे। Impact shader के **8+8 programs** भी इसी तरह मिले। Fleet का payload कुल 805,984 bytes था; न्यूनतम program 1,308 bytes। Smoke के आठ programs तथा vegetation/SpeedTree/grass checks के accepted reports भी उपलब्ध हैं। कुल repository-wide compiler संख्या को बिना समान स्तर के binary receipts के यहाँ बढ़ाकर नहीं बताया गया।

Fleet report SHA `6342fc0c7353d59ca68fdacf313e4aed39aaa12b1d91ff02780fc3c9433ff5a8` है। यह native Editor से API-specific compilation का प्रमाण है। फोन पर driver support, actual pixels, shader stripping, variant residency, GPU pipeline warmup और transparent overdraw अलग जाँच हैं। Native compile के बाद settings restore होने की पुष्टि हुई।


## 5. Native correctness, restart और source-validation परिणाम

यह खंड वास्तविक परीक्षण परिणामों और सहेजे गए प्रमाणों पर आधारित है। मुख्य frozen V4 source-validation gate का जाँचा गया commit `7be322db76c970a2b89ed70ebe5805d7893dfc02` था; उसका Git tree `1b46cfd184648d7532b3ea3688f40f5ac7440220` था। नीचे दिए गए `/tmp/…` प्रमाण-पथ Codespace के हैं। ये अस्थायी प्रमाण हैं, इस रिपोर्ट में शामिल परिणामों का स्रोत हैं; इन्हें स्थायी सार्वजनिक डाउनलोड लिंक नहीं माना जाना चाहिए। Unity परीक्षणों में संस्करण `6000.3.26f1` प्रयोग हुआ।

### 5.1. Canonical 7be का frozen V4 source-validation gate — PASS

इस V4 gate ने निर्धारित योजना और publication manifest की SHA-256 पहचान जाँची, फिर बिना native Unity शुरू किए पूरे स्रोत सत्यापन को चलाया। उसने हर परीक्षण के समय सक्रिय Unity प्रक्रिया होने पर रुकने का नियम लागू किया। परीक्षणों का आधार `/tmp/aaris-forensic-20261206/exact-main-project` था; इसमें कोई Git worktree नहीं बनाया गया।

| जाँच | सत्यापित परिणाम |
|---|---:|
| सभी `Tools/Validation/test_*.py` की unittest discovery | **1,280 परीक्षण PASS** |
| workflow योजना से चुने गए direct validation commands | **123 / 123 PASS** |
| अतिरिक्त C#, Python और YAML syntax checks | **3 / 3 PASS** |
| कुल validation commands | **127 / 127 PASS** |
| setup/dependency/compiler तैयारी के steps | **6 / 6 PASS** |
| summary में दर्ज सभी steps | **133 PASS; 0 FAIL** |
| publication manifest में जाँची गई फाइलें | **58** |
| before/after स्रोत snapshot में प्रविष्टियाँ | **989** |
| before/after स्रोत snapshots | **byte-identical** |
| `accepted` / `sourceInputsUnchanged` | **true / true** |
| इस gate ने native Unity चलाया | **नहीं** |

यहाँ 127 command invocations और 1,280 unit test cases अलग गिनतियाँ हैं। तीन syntax commands को 123 direct commands में नहीं जोड़ा गया है। छह setup steps मिलाने पर 133 recorded steps बनते हैं। इन आँकड़ों को 1,280 native Unity tests, 133 GitHub CI jobs, या फोन पर चले परीक्षणों की संख्या के रूप में प्रस्तुत नहीं किया जाना चाहिए।

**इस V4 run के स्वीकार किए प्रमाण:**

- Summary: `/tmp/aaris-forensic-20261206/source-validation-final-v4-continuation-venvfixed/summary.json`
- पूर्ण launcher log: `/tmp/aaris-forensic-20261206/source-validation-final-v4-continuation-venvfixed.launcher.log`
- Invocation receipt: `/tmp/aaris-forensic-20261206/source-validation-final-v4-continuation-venvfixed.invocation.json`
- प्रत्येक command का अलग log, source snapshots और dependency विवरण: summary वाली directory में।

| प्रमाण | SHA-256 |
|---|---|
| अंतिम `summary.json` | `d3d7092d7dae100df52876467e53018c84f4eb7a6be75fc8fd53eb289a912971` |
| `source-before.json` | `56e9d41d60ada3e00b776fd859d551f805f9f54b28c8c2111974056ce73a2a0a` |
| `source-after.json` | `56e9d41d60ada3e00b776fd859d551f805f9f54b28c8c2111974056ce73a2a0a` |
| 58-file `publication-source-before.json` | `a5d0a02119625cc78ac09ad715bf69374528996bb319e10ae19b0e27741440c0` |
| frozen `run_final_source_validation_v4.py` | `bbe51462d89e222b91f53245fa40c741c4449e0659d62b2c7d0e707604359f16` |
| `final-validation-plan.json` | `8051a96a7a7461e944971f06b8226b9dc738d79944da5da35849e7d7fe2b869a` |
| `publication-manifest-v4.json` | `5f900217f957cc80905135771ede957475447bdbc8b9de39c347972f7921d854` |

Snapshot equality को केवल summary के दावे से स्वीकार नहीं किया गया: दोनों JSON फाइलों की सामग्री, आकार और SHA-256 अलग से पढ़कर मिलाए गए। अंतिम receipt पढ़ते समय Codespace का HEAD भी ऊपर दिए गए `7be322db…` commit पर था। यह सत्यापन-प्रोजेक्ट के शामिल स्रोतों की अपरिवर्तित स्थिति का प्रमाण है। पहले से मौजूद सभी स्थानीय बदलावों के merge के बाद सुरक्षित होने की अलग जाँच का स्थान यह नहीं लेता।

पहला प्रयास `/tmp/aaris-forensic-20261206/source-validation-final-v4-continuation` में virtual environment बनाते समय `ensurepip` अनुपलब्ध होने के कारण रुक गया था। उस प्रयास में कोई validation test नहीं चला; उसके failure receipt को रखा गया है और उसे gameplay failure नहीं माना गया है। अनुमोदित सामान्य package installation से `python3.10-venv` उपलब्ध कराने के बाद उसी frozen launcher को अलग output directory में चलाया गया। Installer के logs और downloaded intermediates `/tmp/aaris-forensic-20261206/python-venv-prerequisite` में रखे गए। Installation के पहले और बाद जाँचे गए 20 repository config/hook फाइलों के hashes समान रहे।

### 5.2. तीन वास्तविक, तेज किए गए Play Again transitions — PASS

Lifecycle harness ने वास्तविक production UI के सक्रिय और interactable `Play Again` button का `onClick.Invoke()` चलाया। उसने उसी button को दोबारा invoke करके double-tap भी जाँचा; यह केवल कोई निजी scene-reset helper बुलाने वाला परीक्षण नहीं था। हर transition में पुराने world के native authorities के समाप्त होने और pause/audio की वैश्विक स्थिति बहाल होने की प्रतीक्षा की गई।

तीन वास्तविक restart transitions के लिए चार world instances देखे गए। पहले तीन rounds के outcomes क्रमशः victory, defeat और victory थे। चौथा world restart के बाद स्थिर स्थिति का snapshot था; उसे चौथा पूरा खेला गया match या चौथी victory/defeat के रूप में नहीं गिना गया। Spawn और landing को तेज किया गया तथा outcomes नियंत्रित तरीके से उत्पन्न किए गए। इसलिए **तीन वास्तविक accelerated transitions PASS** कहना सही है; **फोन पर तीन पूरे 15–30 मिनट के matches खेले गए** कहना सही नहीं होगा।

| Lifecycle माप | परिणाम |
|---|---:|
| सफल production Play Again transitions | **3** |
| world scene loads | **4** |
| loading scene loads | **3** |
| पुराने world unloads | **3** |
| प्रत्येक world में spawn हुए rivals | **100 / 100 / 100 / 100** |
| runtime errors | **0** |
| AudioSource counts | **21 / 21 / 21 / 21** |
| audio roots | **हर snapshot में 1** |
| player, director, match-end authority, audio director, impact pool, death-crate world | **प्रत्येक प्रकार का हर snapshot में 1** |
| low-memory event subscribers | **6, स्थिर** |
| log event subscribers | **22, स्थिर** |
| scene-loaded event subscribers | **3, स्थिर** |
| सीधे नष्ट हो चुके Unity target से जुड़े stale subscribers | **0** |

**मेमोरी को ईमानदारी से पढ़ना:** पहले cold world से चौथे world तक reported allocated memory **+317,806,977 bytes** और managed memory **−163,840 bytes** बदली। पहले import/use, Editor caches और QA में retained objects इस तुलना को प्रभावित करते हैं; cold delta को न तो स्वतः gameplay leak कहा गया, न छिपाया गया। अधिक तुलनीय warm दूसरे world से चौथे world के snapshots में ये बदलाव मिले:

| Warm दूसरे → चौथे world का snapshot delta | परिणाम |
|---|---:|
| reported allocated memory | **+311,911 bytes** |
| managed memory | **+8,192 bytes** |
| GameObjects | **−6** |
| AudioSources | **0** |
| materials | **−10** |
| meshes | **+12** |

इस accelerated run में singleton, AudioSource और subscriber counts का स्थिर रहना दोहराए गए restart पर लगातार पुराने gameplay authorities बचने की समस्या के विरुद्ध अच्छा प्रमाण है। इससे सारे संभावित leaks का समाप्त होना सिद्ध नहीं होता। Forced managed GC केवल snapshot बिंदुओं पर लागू था; माप Android process RSS/PSS नहीं है। Closures के अंदर अप्रत्यक्ष references सहित हर सम्भव event retention route की exhaustive जाँच भी इस direct Unity-target subscriber निरीक्षण से सिद्ध नहीं होती।

**प्रमाण:** `/tmp/aaris-forensic-resume-o40dov35/fresh-native/lifecycle/aaris-forensic-match-lifecycle-qa/report.json` — SHA-256 `3d28aef9d6b85bbafadd27d34f8a69cc30de7ff2b9650af386264d0761767169`। संबंधित lifecycle QA स्रोत को मुख्य `7be…` snapshot से byte-for-byte मिलाया गया; बाद के चार QA बदलावों में यह file नहीं बदली।

### 5.3. इनपुट/action edge cases और deferred vehicle audio — PASS

Input और audio gates के final reports पढ़े गए, और पूरे logs में teardown सहित exception, assertion, C# compiler error, crash तथा fatal संकेतों की जाँच की गई। इन तीन runs के logs में ऐसे संकेत नहीं मिले।

| Native gate | PASS checks | Report SHA-256 |
|---|---:|---|
| Input edit | **27** | `2a289ae113f885a55b53c15ec7d845d5a12dc03a5dbe91c15907da65321c6577` |
| Input play | **28** | `8a311f85c83c0ccf53403d067cb6fef22fa47d4c2a1f31d24d30ff4e2466c277` |
| Deferred vehicle audio | **20** | `bda54e096968ef773474e9aee563a59ce21711099ffc3d7ede3587a5c97dce17` |

ये reports और full logs `/tmp/aaris-forensic-resume-o40dov35/final-input-audio-android` के क्रमशः `input-edit`, `input-play` और `deferred-audio` output समूहों में हैं। संबंधित player-action और deferred-audio QA स्रोत मुख्य `7be…` snapshot से byte-identical पाए गए; बाद के चार QA बदलावों में ये files नहीं बदलीं। Counts को तीन suites के assertions के रूप में पढ़ें; ये अपने-आप सभी सम्भव button permutations की exhaustive संख्या नहीं हैं।

Deferred-audio परीक्षण में वास्तविक native `AudioSource` को destroy करके Unity के destroyed-object/fake-null व्यवहार को exercise किया गया। उस स्थिति में अतिरिक्त AudioSources बनने और बार-बार start cue बजने के विरुद्ध checks PASS हुए। इससे उस जाँचे गए lifecycle route की पुष्टि होती है। केवल mock object या साधारण C# `null` की जाँच से यह परिणाम नहीं निकाला गया।

**एक आवश्यक सीमा:** `PlayerActionEdgeQA` के internal error latch की coverage starting/running अवस्थाओं तक सीमित है; stopping अवस्था को उसी latch से पूर्णतः आवृत नहीं बताया गया। इस run में पूरी exit/teardown log की अलग जाँच में errors नहीं मिले, इसलिए उपलब्ध run साफ है। इसे latch की भविष्य की हर teardown त्रुटि पकड़ने की क्षमता का दावा नहीं बनाया गया।

Editor का null/virtual audio environment Android audio mixer, speaker output, Bluetooth route परिवर्तन, focus loss या device interruption का पूरा विकल्प नहीं है। इन reports से वास्तविक फोन पर हर audio route और सभी simultaneous fire/reload/heal/vehicle/death input combinations सत्यापित होने का दावा नहीं किया गया।

### 5.4. Android managed compilation — PASS, 18 warnings स्पष्ट रूप से दर्ज

मुख्य `7be322d…` snapshot के exact-source Android managed gate का accepted प्रमाण `/tmp/aaris-forensic-20261206/resume-android-managed-final-v4/results/managed-compile-evidence.json` है। इस run ने स्पष्ट `BuildTarget.Android` और `BuildTargetGroup.Android` के साथ player managed assemblies संकलित कीं; `editorScripts=false` था। Guard probes ने वास्तविक `UNITY_ANDROID` मार्ग, Android grenade-pool code और IL2CPP scripting define की उपस्थिति की पुष्टि की। यह केवल Editor compilation को Android test नाम देने वाला परिणाम नहीं था। अंतिम opt-in World और startup QA वाले 59-file candidate का अलग Android managed repeat तैयार और peer-reviewed है, लेकिन अभी चला नहीं है।

| माप/guard | परिणाम |
|---|---|
| returned managed assemblies | **19** |
| compilation समय | **54.3403558 seconds** |
| compiler errors | **0** |
| native errors | **0** |
| पूरे Unity session में observed warnings | **18**, सभी दर्ज; केवल returned Android assemblies की warning-count नहीं |
| source inputs before/after | **258**, अस्थायी guard probes सहित अपरिवर्तित |
| settings before/after | **24**, अपरिवर्तित |
| active Editor target/group | **StandaloneLinux64 / Standalone**, before/after समान |
| `wasBuildingPlayer` before/after | **false / false** |
| APK build | **नहीं किया गया** |

Android managed gate के पूरे Editor session में 18 compiler warnings दर्ज हुईं। सभी warnings के assembly paths `Library/ScriptAssemblies/` थे: 16 `Assembly-CSharp-Editor.dll`, और 2 Editor के `Assembly-CSharp.dll` से। इसलिए इन्हें returned Android player assemblies की 18 warnings नहीं कहा गया:

- **Editor source files से 16 warnings:** दो CS0252 reference-comparison warnings और 14 obsolete `ShaderUtil` API warnings।
- **Runtime source file की Editor compilation से 2 CS0414 warnings:** `AarisMobileRuntime.adaptiveAndroidResolution` और `AarisMobileRuntime.minimumAndroidRenderScale` unused fields। इनके consumers Android-only compilation में हैं; Editor/bootstrap warnings को Android player assemblies के unused-field प्रमाण के रूप में नहीं पढ़ना चाहिए।

पहले अलग Android managed प्रयास में लंबे `TMPDIR` के कारण Bee IPC Unix-domain socket के लिए `SocketAddress.Size` failure आया था। उसे असफल setup/harness run के रूप में रखा गया है; उसमें C# compiler errors नहीं थे। अंतिम accepted run अलग है और उसके guards तथा source/settings receipts जाँचे गए हैं। Duplicate प्रयास ने पहले से सक्रिय Unity मिलने पर स्वयं रुककर कोई project बदलाव नहीं किया; उसे दूसरी सफल compilation नहीं गिना गया।

इस gate से **Android managed compilation और जाँचे गए Android conditional-code paths** स्थापित होते हैं। इससे IL2CPP का native C++ conversion, native link, managed stripping, installed Android player execution, GLES3/Vulkan rendering correctness या 4GB फोन पर memory safety सिद्ध नहीं होती। Shader cross-compilation के प्रमाण अपने अलग खंड में पढ़े जाने चाहिए; वे भी अपने-आप वास्तविक Adreno 610 frame time या pixels का प्रमाण नहीं हैं।

### 5.5. Scene/prefab/assets reference validation — PASS_RUNTIME_COMPONENTS

यह audit enabled build scenes और prefab assets को native Unity में खोलकर runtime-reachable components/material references देखता है। सफल runtime परिणाम के साथ non-runtime authoring metadata की शेष findings भी दर्ज रखी गई हैं।

| Audit coverage / finding | परिणाम |
|---|---:|
| enabled build scenes | **15** |
| prefabs | **138** |
| GameObjects inspected | **1,664** |
| renderers | **1,037** |
| materials | **275** |
| runtime-reachable missing MonoBehaviours | **0** |
| failed asset/scene loads | **0** |
| runtime null-material findings | **0** |
| shader findings, इस audit के जाँचे हुए दायरे में | **0** |
| native errors / warnings | **0 / 0** |
| शेष missing components, सभी non-runtime | **13** |

इन **13 non-runtime missing components** में **12 EditorOnly Bookmarks children** और **1 निष्क्रिय, उपयोग में न आने वाला SatelliteShot child** था। Report में इनके लिए `runtimeReachable=false` है। इसलिए runtime scenes/prefabs में टूटे live MonoBehaviour references न मिलना सही निष्कर्ष है; repository में किसी भी प्रकार की missing metadata बिल्कुल नहीं है, यह निष्कर्ष सही नहीं होगा।

इसके अतिरिक्त पाँच flagged assets में missing ScriptableObject authoring metadata रहा। इनमें उपयोग योग्य `TacticalBush` और `Bush_Red` materials भी शामिल थे। इन्हें live missing-material failure नहीं माना गया, क्योंकि actual material assets उपयोग योग्य थे और runtime material checks PASS थे। यह authoring/import metadata की अलग शेष finding है; इसे runtime PASS के पीछे छिपाया नहीं गया।

**प्रमाण:** `/tmp/aaris-forensic-resume-o40dov35/fresh-native/assets/aaris-forensic-asset-reference-qa/report.json` — SHA-256 `6ece73fa89e353a31bb2abb3d57e6ffa7a2f9e9c0d495de35541f04ae662fc26`। संबंधित asset-reference QA स्रोत को मुख्य `7be…` snapshot से byte-for-byte मिलाया गया; बाद के चार QA बदलावों में यह file नहीं बदली।

इस audit का graphics backend Null था, इसलिए `Shader.isSupported` की device-support जाँच जानबूझकर skip हुई। Native load/reference checks उपयोगी हैं, लेकिन इससे फोन पर pixels, material visual quality, shader variants की shipping उपलब्धता, actual draw calls या transparent overdraw स्थापित नहीं होते।



### 5.6. Material QA का Editor startup ordering — positive चरण देखा गया, पूरा run लंबित

कुछ isolated material/road attempts में fleet या driving शुरू होने से पहले `SearchDatabase.EnumerateAll` से exception आया। Unity `6000.3.26f1` के exact-tag स्रोत और installed Editor assembly का IL पढ़कर क्रम जाँचा गया: Search का delayed startup callback default database माँगता है; पहली database creation, Play transition पहले से requested हो तो जल्दी लौट सकती है; खाली database list पर अगला access exception पैदा कर सकता है। Material QA का पुराना `Run` तुरंत `EnterPlaymode` माँगता था। यह प्रमाणित Editor/QA startup route है; इसे Android gameplay crash या production catalog corruption नहीं कहा गया।

प्रस्तावित QA सुधार दो successive `EditorApplication.delayCall` dispatches के बाद Play माँगता है। वह शुरू से error latch चालू रखता है, duplicate `Run` को state/deadline reset करने से पहले रोकता है, वास्तविक `EnteredPlayMode` event तक pending state रखता है और 120-second startup deadline जाँचता है। Pre-Play failure explicit FAIL evidence और nonzero exit देता है; जिन physics/time baselines का initialization अभी हुआ ही नहीं उन्हें restore करने की कोशिश नहीं करता। Fleet, ownership, full-log error और final Play-exit acceptance predicates बनाए रखे गए हैं। यह arbitrary asynchronous indexing के पूर्ण होने की guarantee नहीं है।

Source SHA-256 `53205148e729e2bd1670ff67cdf07b32bc101f81b0c8ef6d27b7530066fc28e5` है। Positive native चरण में original `{}` Search settings और पहले से अनुपस्थित Search index के साथ indexing enabled थी। Guarded runner ने `END_STARTUP_VERIFICATION positive nativeExit 0` दिया: default database initialization का Play request से पहले लौटना, चार models और दो material-lifecycle cases, ownership/source/error/Play-exit gates, default stage timing का compiled IL proof तथा उस चरण के Search state की restoration आवश्यक थे।

उसके बाद उसी command ने `BEGIN_STARTUP_VERIFICATION negative` भेजा और terminal delivery रुक गई। Negative case जानबूझकर एक निश्चित startup error inject करता है; अपेक्षित native परिणाम FAIL/exit 1 है, साथ में duplicate-call guard, unchanged error/deadline snapshots और कोई Play transition न होने की पुष्टि चाहिए। **इस negative case का वास्तविक result, पूरे wrapper का exit, raw detailed proof और सभी 61 मूल entries की अंतिम restoration अभी अज्ञात हैं।** तैयार test logic या positive phase को इनका विकल्प नहीं माना गया। उसी command को reconcile करना बाकी है; duplicate run नहीं चलाया गया।

Exact-tag primary sources: [SearchInit.cs](https://github.com/Unity-Technologies/UnityCsReference/blob/6000.3.26f1/Modules/QuickSearch/Editor/SearchInit.cs), [SearchDatabase.cs](https://github.com/Unity-Technologies/UnityCsReference/blob/6000.3.26f1/Modules/QuickSearch/Editor/Indexing/SearchDatabase.cs), [EditorApplication.cs](https://github.com/Unity-Technologies/UnityCsReference/blob/6000.3.26f1/Editor/Mono/EditorApplication.cs)। Native output directory: `/tmp/aaris-forensic-continuation-20261206/material-startup-cold-verification-v2`; command `job_312ce592d0e9871b6df67d129a61b1a4`, last delivered sequence 5।

## 6. विफल/बहिष्कृत प्रयास और उनकी वजह

| प्रयास | वास्तविक परिणाम | अंतिम निष्कर्ष में उसका उपयोग |
|---|---|---|
| पुरानी copied Unity import cache में settlement catalog | Load failure; fresh import में ठीक | Cache को ठीक स्रोत का विकल्प नहीं माना; clean-import fixture पर native validation दोहराया गया। |
| पहले final-zone wall setup में दो valid walls नहीं मिलीं | Capture से पहले setup FAIL | Bounded observer/aim search ने production placement rules के भीतर setup सुधारा; असफल run pass-count में नहीं। |
| पुराने road baseline और candidate | दोनों stalled | सफल route या causal performance A/B से बाहर; diagnostic आधार। |
| पहले road diagnostic में road-002 natural plan से अनुपस्थित | Movement से पहले fixture selection FAIL | Random plan में vehicle/type डालकर pass नहीं बनाया; अलग retry दर्ज। |
| पहले source gate में ensurepip अनुपलब्ध | Setup FAIL, tests शुरू नहीं हुए | सामान्य venv dependency उपलब्ध होने के बाद अपरिवर्तित frozen suite अलग output में PASS। |
| Android managed compile का लंबा TMPDIR | Bee socket path/setup FAIL | Short temporary path वाले स्वतंत्र, guarded exact-source run से accepted compile। |
| Duplicate native job | दूसरी Unity सक्रिय होने पर स्वयं रुका | किसी source edit से पहले abort; नया pass नहीं गिना। |
| Fleet shader run with Null graphics | Graphics guard ने रोका | Native OpenGLCore compilation run का वास्तविक output इस्तेमाल किया। |
| Exact V4 final-zone के दौरान अन्य native workload | Functional PASS, timing confounded | Performance comparison से बाहर। |
| नए isolated vehicle/road attempts में Editor Search startup | Fleet/movement शुरू होने से पहले `SearchDatabase.EnumerateAll` exception | Unity 6000.3.26f1 source तथा installed IL से startup/Play Mode ordering जाँची गई; ये attempts performance sample नहीं हैं। |
| Allocation calibration unavailable | `allocatedBytes=-1` | “Zero allocation” का दावा नहीं। |

पुराने failed command arguments, stale textual assertions और literal environment-variable output paths को भी पुराने successful suite की गिनती में नहीं मिलाया गया। Frozen V4 का स्वीकार किया गया invocation और उसके unchanged-source receipts अलग हैं।

## 7. GitHub CI, प्रकाशन और स्थानीय बदलावों की सुरक्षा

### 7.1 मूल स्थानीय काम सुरक्षित रखने की व्यवस्था

काम सीधे चुने हुए Cloudflare-connected Codespace `/workspaces/Unity-Game-Aris` पर हुआ। कोई Git worktree नहीं बनाया गया। Source-validation और native testing के लिए `/tmp` के ordinary project snapshots इस्तेमाल हुए। सभी अस्थायी scripts, logs, traces और preservation backups `/tmp` के अंदर रहे।

पहले agent की preservation सूची में **95 paths** थे। Continuation की शुरुआत में Git में **53 dirty paths** दिखे। दोनों सूचियों के file bytes, SHA-256, mode और deleted/missing अवस्था अलग से पढ़कर मिलाए गए; mismatches शून्य थे। पहली staged diff खाली थी। इसलिए केवल वर्तमान status की 53 पंक्तियों को पूरा preservation set नहीं माना गया।

Publication में केवल reviewed files को `/tmp` के अलग index से stage करना निर्धारित है; किसी dirty working-file को सामान्य `git add` करके चुपचाप PR में नहीं मिलाया जाता। Normal commit/push के Git LFS hooks चालू रहते हैं। पहले से मौजूद config और hooks की 20-entry hash/mode receipt भी रखी गई है। Git reset, clean, stash या force push का उपयोग नहीं किया गया।

इस report का अलग **Docs-only checkpoint** connection बंद होने के दौरान GitHub Git-data API से उसी draft PR पर, ज्ञात parent और expected-head guard के साथ सुरक्षित किया गया है। इसमें केवल यह नई Markdown file शामिल है; Codespace की working files/index/config/hooks नहीं बदले गए। इस API checkpoint में स्थानीय Git hooks execute होने का दावा नहीं है; उन्हें disable भी नहीं किया गया। Connection लौटने पर सुरक्षित किए local paths और नए file collision की जाँच के बाद ही सामान्य fast-forward होगा। Final source publication की ऊपर दी अलग-index/normal-hook प्रक्रिया अभी बाकी है।

स्रोत tests isolated committed snapshot पर चले हैं। User के सुरक्षित रखे गए स्थानीय overrides के साथ working-tree build को उसी tested snapshot के बराबर नहीं कहा गया है।

### 7.2 CI और अंतिम प्रकाशन पहचान

इस दस्तावेज़ के source/QA प्रमाण का प्रकाशित commit `91aa255578a1454e152451f6c96545fb389ae6b7` है; उसका parent `7be322db76c970a2b89ed70ebe5805d7893dfc02` है। उस commit में चार reviewed road/final-zone QA files ही बदलीं; GitHub blobs को reviewed SHA-256 से स्वतंत्र रूप से मिलाया गया। अंतिम दो material/startup refinements और यह report अभी उस commit में शामिल नहीं हैं।

6 दिसंबर 2026, **19:52:38 भारतीय समय** पर exact `91aa…` head के **15 लागू PR jobs PASS**, अलग push backup-sync job **PASS**, और दो native jobs **SKIPPED** थे; failed/pending/incomplete checks शून्य थे। दोनों native job-level branch allowlists में यह branch नहीं है और ये conditions main baseline से अपरिवर्तित मिलीं। इसलिए skips को native success नहीं गिना गया। [Native source job](https://github.com/sundamunda299-rok/Unity-Game-Aris/actions/runs/47659264668/job/146112793366), [mobile native compile job](https://github.com/sundamunda299-rok/Unity-Game-Aris/actions/runs/47659264629/job/146112792627) और [सभी checks](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/141/checks) उपलब्ध हैं। CI receipt SHA-256 `da585f0c3d8196b8c1dc15d8f607092ad53f510dde483b6dbcf50834ee6df176` है।

सफल jobs के logs में Node.js 20 action deprecation की warning थी; runner Node.js 24 इस्तेमाल कर रहा था। यह current job failure नहीं था। इस audit में workflow versions या branch skip policy को बदलकर हरे checks नहीं बनाए गए।

प्रस्तावित final source set के 59-file manifest का SHA-256 `ea31385146b957d30f9f5c65595df8bc742c19c026c6486dfdb9af61d8499bac` है। Frozen 1,280-test/123-validator source gate और Android managed compilation repeat के runners तैयार तथा स्वतंत्र रूप से reviewed हैं, **अभी execute नहीं हुए हैं**। PR draft है; final publication, नए exact-head checks, merge, Codespace main sync और उसके बाद preservation verification बाकी हैं।


अंतिम publication होने पर report को शामिल करने वाले commit और merge की पहचान Git history तथा PR में दर्ज होगी। इस draft में कोई अनुमानित final commit/merge SHA नहीं दिया गया।

### 7.3. वर्तमान connection blocker और आगे का सुरक्षित क्रम

6 दिसंबर को agent heartbeat **19:40:21 भारतीय समय** के बाद नहीं बढ़ी; अंतिम दिखाई दिया agent request लगभग **19:40:43** पर था। Cloudflare management reads चलते रहे, लेकिन command channel offline था। उसी repository की ताज़ा [power/status जाँच #142](https://github.com/sundamunda299-rok/Unity-Game-Aris/issues/142#issuecomment-7458847395) ने `AARIS_POWER_HOST_AUTHORIZATION_REQUIRED`, provider state `Unknown` लौटाया। यह merge की अनुमति का प्रश्न नहीं है; hosting-account connection का वास्तविक blocker है।

Bounded current Cloudflare observability review में `$metadata.error` तथा पुरानी exact daily-quota error के matches शून्य थे। इसलिए इस रुकावट को quota exhaustion या automatic midnight recovery नहीं कहा गया। Client, host, network या unobserved edge failure में से मूल कारण अभी स्थापित नहीं है।

Existing native job तथा export job के final outcomes अज्ञात हैं। इसी कारण कोई restart, duplicate test, queue-row reset या अनुमानित success नहीं किया गया। Connection लौटने पर पहले उन्हीं commands के outcomes और temporary project restoration पढ़ने हैं; फिर original checkout HEAD/index तथा दोनों 95/53-path preservation sets और 20 config/hook entries मिलानी हैं। **91aa publication के बाद इन स्थानीय hashes की ताज़ा पुष्टि अभी उपलब्ध नहीं है।** इसके बाद final candidate gates, reviewed publication, exact-head CI, normal merge, same-checkout main synchronization और अंतिम hash/mode/deletion checks पूरे होंगे।

## 8. वास्तविक Snapdragon 680 / Adreno 610 पर शेष release gate

इस कार्य में APK नहीं बनाया गया। Android managed compilation तथा native shader cross-compilation पूरी हुई, लेकिन install किया हुआ IL2CPP player उपलब्ध नहीं था। इसलिए नीचे की जाँचें अभी device evidence माँगती हैं।

| वास्तविक device scenario | क्या मापना है | सफलता/समस्या पहचान |
|---|---|---|
| First launch, first car/bike, पहली नई district/detail scene | CPU/GPU frame time, async loading, material/texture upload, shader/pipeline creation, native allocation | Setup और steady-state अलग; हर >20 ms CPU spike का marker/stack; 30 FPS pacing में >50/>100 ms पूरे-frame outliers अलग। |
| समान seed/route/car का baseline और candidate | P50/P95/P99/Max, >budget counts, GC bytes/frame, streaming activation slices | एक जैसा player build, device, API, thermal state और scenario; repeated alternating order; खराब measured optimization वापस हटे। |
| 15–30 minutes और अंतिम छोटा zone | Thermal throttling, CPU/GPU frequency, draw/SetPass/shadow passes, overdraw, mixer voices, pauses | Charging/temperature/brightness स्थिर दर्ज हों; पहले और आखिरी 5 minutes की तुलना। |
| वास्तविक touch spam और interruption | Fire+reload+medkit+gloo+jump+vehicle, death, scope/hit, app pause/focus, audio route | कोई stuck action, duplicate throw, orphan driver या permanently muted loop नहीं; releases स्वीकार हों। |
| तीन लम्बे matches / Play Again | Android PSS/RSS, native/managed/graphics memory, retained objects, pools/events | Warm settled baselines तुलना; सिर्फ forced GC का snapshot पर्याप्त नहीं; बढ़ती plateau या OOM सीमा खोजें। |
| GLES3 shipping backend और Vulkan compatibility build | Pixels, supported variants, driver validation, shader stripping, IL2CPP/link behavior | Cross-compile PASS से missing runtime variant या driver issue अनुपस्थित नहीं मानना। |

उपलब्ध source/native/CI प्रमाण और उनकी सीमाएँ ऊपर दर्ज हैं। Connection के कारण रुके final candidate gates खंड 7 में अलग दिए गए हैं। GPU तथा handset thermal/memory की जो चीज़ें इस headless environment में मापी ही नहीं जा सकतीं, वे इस device gate में रहती हैं। Device परिणाम आने तक 60 FPS, सभी spikes <20 ms, zero GC, zero leak या “हर सम्भव bug खत्म” का दावा नहीं किया गया।

## 9. पुनरुत्पादन और प्रमाण कहाँ देखें

मुख्य जाँचें repository के `Assets/AarisWorld/Editor/` QA entrypoints और `Tools/Validation/` validators में हैं। GitHub PR में वर्तमान changed-file list, commits और exact-head Actions परिणाम उपलब्ध हैं। Private native logs, traces और preservation backups संबंधित `/tmp` evidence directories में रखे गए; इस दस्तावेज़ में उनके non-secret सार और प्रमुख hashes हैं।

- Runtime/source identity: ऊपर दिए baseline, source commit और V4 manifest SHA `5f900217f957cc80905135771ede957475447bdbc8b9de39c347972f7921d854`।
- V4 full source summary SHA `d3d7092d7dae100df52876467e53018c84f4eb7a6be75fc8fd53eb289a912971`; source-before/source-after दोनों SHA `56e9d41d60ada3e00b776fd859d551f805f9f54b28c8c2111974056ce73a2a0a`।
- Final V4 functional moving-car result SHA `2b76584923283bca61abee446ee3ad9bbf667d9108558e4fb8ce78f959a090c8`।
- Android managed result SHA `5d5739110cdc318b244ce2ab79b26fa763520465a5efcc44ef41405ae3801c04`।
- Local-preservation baseline: पहली agent snapshot के 95 paths तथा इस continuation के 53 dirty paths; modes, missing-file state और SHA-256 साथ जाँचे जाते हैं।

केवल report filename या sourceCommit label को प्रमाण नहीं माना गया; जहाँ उपलब्ध था वहाँ actual content hashes, process exit और native error state साथ मिलाए गए।
