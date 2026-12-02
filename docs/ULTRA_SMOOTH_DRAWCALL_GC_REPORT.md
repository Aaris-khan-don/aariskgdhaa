# Aaris मोबाइल परफॉर्मेंस ऑडिट · 2 दिसंबर 2026

## ड्रॉ कॉल्स पर दूसरी जाँच · 2 दिसंबर 2026

यह जाँच `sundamunda299-rok/Unity-Game-Aris` की मौजूदा `main` पर `2dc6445f07b85f6fecf8303c3b5186157f6c9951` से शुरू हुई। उसी SHA को Cloudflare से जुड़े Codespace में भी मिलाया गया और Unity 6000.3.26f1 में बदलावों की जाँच की गई। नीचे की गिनती इस बार के बदलावों की है।

### कहाँ रेंडरिंग का काम घटा

| हिस्सा | पहले | अब | गिनती का मतलब |
|---|---:|---:|---|
| मुख्य गेम कैमरा | 1 depth texture और 1 पूरे रिज़ॉल्यूशन की opaque-color texture का अनुरोध | दोनों अनुरोध बंद | URP ज़रूरत के अनुसार copy या अलग depth pass चुनती है। सामान्य depth testing, छाया और दूसरे कैमरों की pipeline settings सुरक्षित हैं। |
| एयरफ़ील्ड की रनवे मार्किंग | 11 renderers, 11 slots | 3 renderers, 3 slots | तीन भौगोलिक समूह, सबसे बड़ा 62 मीटर। सभी 66 indices, positions, normals, UVs और साझा material का मिलान हुआ। |
| पाँच ईंट की इमारतों के तीन LOD और उनके दूर वाले proxy | 20 renderers × 3 slots = 60 | वही renderers × 2 slots = 40 | छत और दीवार का material एक ही था। दोनों की triangles अब उसी submesh में हैं। पास के LOD पर एक slot प्रति दिखाई देने वाली इमारत बचता है। Grouped district proxy के समय अलग गिनती लागू होती है। |
| दिखाई देती गाड़ी की लाइटें | सामान्य स्थिति में 8, reverse में 10 renderers | सामान्य स्थिति में 3, reverse में 4 | दोनों ओर के बेज़ल, हेडलाइट, ब्रेक लाइट और रिवर्स लाइट अपने-अपने समूह में हैं। सभी 180 indices, अलग रंग/स्थिति, स्पॉटलाइट का केंद्र और 52/68 मीटर का LOD सुरक्षित हैं। |
| ड्राइविंग HUD की रिंग और तीर | 2 अलग textures | 1 साझा atlas | हर glyph 128 × 128 का है। रिंग और तीर अब एक ही canvas में texture बदलने की बाधा हटाते हैं। Font और बाकी canvas अलग हैं। |

कैमरा के लिए build में शामिल दृश्यों की 1,071 asset dependencies जाँची गईं। उनमें demo का `WaterDepthBased` graph शामिल नहीं था। खेल में समुद्र और नहर `CoastalWater` material इस्तेमाल करते हैं, जो दोनों copied textures के बिना अपना रंग निकालता है। सक्रिय renderer में अतिरिक्त render features नहीं हैं। URP asset पर global options मौजूद हैं और गेम कैमरा पर बदलाव स्पष्ट रूप से सेट है। कोई नया दृश्य अगर scene-color या scene-depth sampling जोड़े, तो उसके camera overrides उसी आवश्यकता के मुताबिक सेट होने चाहिए।

इमारतों के लिए native परीक्षण ने पाँचों इमारतों और सभी संदर्भों की जाँच की। पुराने और नए meshes में brick और trim के triangle indices, vertex संख्या और bounds का मिलान हुआ। आने वाले persistent house bake में वही merge लागू होता है। अलग expansion baker का 3-slot format भी बनाकर जाँचा गया। दोनों रास्तों की collision geometry एक जैसी निकली। गाड़ियों के चार छोटे meshes नई गाड़ी बनते समय बनते हैं, pooled गाड़ी में फिर इस्तेमाल होते हैं और उनकी सफ़ाई lamp root के साथ होती है। ड्राइविंग glyph के 16,384 छोटे raster गणनाएँ अब पहले atlas के साथ होती हैं। कुल texture क्षेत्र 147,456 texels ही है।

### मैप ग्रिड, foliage और बीच-बीच की अटकन

पहले से 13 additive detail scenes और 94 staged visual roots हैं। मुख्य मैप में 22 baked HLOD groups हैं, जिनमें 71 इमारती silhouettes शामिल हैं। पास का detail 90 मीटर margin पर माँगा जाता है और 170 मीटर margin पर हटता है। सक्रिय और retiring detail दोनों मौजूदा साझा frame budget इस्तेमाल करते हैं। छोटी मौजूदा सूची सीधे scan होती है। 32 या अधिक cells वाली सूची के लिए streamer के पास spatial index भी है। ज़मीन की collisions के लिए अलग 250 मीटर grid और 55 मीटर activation है।

इस बार collision grid के सामान्य और बड़े collider वाले रास्ते हर योग्य candidate की native `enabled` property एक बार पढ़ते हैं। पूरी तरह जाँचे जाने वाले candidate पर पहले यह तीन बार पढ़ी जाती थी। इसे cache करने से enable/disable के फैसले, मौजूदा दूरी, वाहन के नीचे support और तत्काल teleport refresh वही रहते हैं। Baseline fixture में 618,099 जाँचें और नए one-read assertions वाले candidate fixture में 623,323 जाँचें पास हुईं। सीमा से बाहर के 42,776 candidates में native state reads शून्य रहे।

पैराशूट HUD में मान पहले गोल किए जाते थे और उसी label को बार-बार बनाया जाता था। अब गोल altitude, speed या drop phase बदलने पर ही नया label बनता है। असली C# विधियों को एक ही Mono runtime पर 10,000 बार समान values के साथ चलाने पर 2,720,000 से 0 managed bytes आए। सभी छह phase transitions पर label दोनों तरीकों से बराबर था। यह नियंत्रित HUD माप है। पूरे Android frame की GC जाँच device capture में होगी।

चारों terrain tiles पर 7,508 पेड़ और 102 detail prototype slots मिले। सभी 102 slots और चारों terrain heightmaps पर native instancing पहले से चालू है। घास के prefab तथा सामग्री में shadow casting पहले से बंद है। पास के पेड़ों की असली छाया और दूर के tree billboard/LOD पहले से अलग हैं। कमजोर Android tier में broad view पर detail 80 मीटर, पेड़ 600 मीटर, shadow distance 120 मीटर और दो cascades की सीमा पहले से है। पेड़ या झाड़ी को और दूर से हटाने से scoped view और दृश्य cover बदल सकता था। उसी foliage पर कैमरे की अनावश्यक pass requests हटाने का रास्ता चुना गया।

### मेन एजेंट और Adreno 610 समीक्षा

- मेन एजेंट ने पूरे कैमरे का render खर्च देखा। को-पायलट ने demo water graph और वास्तविक ocean material का अंतर साबित करने को कहा। इसीलिए camera-only बदलाव को native dependencies और असली saved bindings से जाँचा गया।
- को-पायलट ने दिखाया कि stream हुए 13 क्षेत्रों को छोटे grid में फिर से काटने से ज़्यादा load और unload बन सकते हैं। मेन एजेंट ने अलग collider grid की native state reads घटाईं और authored detail के अंदर समान material की submissions कम कीं।
- इमारतों का पहला समाधान shared geometry builder में था। समीक्षा ने पकड़ा कि expansion baker उसी builder से तीन material slots माँगता है। अंतिम बदलाव persistent houses में स्पष्ट opt-in है और native परीक्षण दोनों तरीकों से बनाया गया।
- कार के समान अवस्था वाले हिस्से साथ draw होते हैं। दूर के rivals में पहले से साझा 84-triangle mesh, instancing वाला material और per-rival culling मौजूद हैं। SRP Batcher के लिए आज़माए गए shader बदलाव पर Unity ने दोनों versions में compatibility code 1 लौटाया। अतिरिक्त लाभ की पुष्टि न मिलने पर उस प्रयोग को commit से हटाया गया। [Unity की SRP Batcher और GPU instancing जाँच](https://docs.unity.cn/Components/SRPBatcher-Incompatible.html)

### सत्यापन और फ़ोन का माप

- Cloudflare ने सही Codespace पर read-only preflight और Unity native जाँच का output लौटाया। Unity ने 13 detail scenes, 94 staged roots और उनके fallback references दुबारा खोले। संयुक्त रनवे और इमारतों के meshes के साथ camera overrides, car render groups और 384 × 384 HUD atlas की जाँच पास हुई।
- मोबाइल gameplay loops, vehicle, HUD, collider, foliage, combat visibility और additive streaming की 85 संबंधित Python जाँचें पास हुईं। Vehicle system, drive hardening और mobile hot paths की अलग जाँचें भी पास हुईं। Mono A/B में telemetry और collider के वास्तविक C# रास्ते चलाए गए।
- Unity के native shader import में सभी 32 project shaders पर compile errors शून्य थे। Software OpenGL पर saved world और अलग coastal material दोनों के render probes ने खाली frames दिए। इससे वास्तविक Draw Calls, Batches, SetPass या pixel तुलना के लिए उपयोगी capture उपलब्ध नहीं हुआ। तालिका में native renderer, submesh और texture-request की गिनती दी गई है।
- पूरे Snapdragon 680 / Adreno 610 मैच के Draw Calls, Batches, SetPass, GPU frame time और p95/p99 इस सत्र में उपलब्ध नहीं थे। 30 FPS लक्ष्य का frame budget 33.3 ms है। खेल में स्थिर 30 FPS, शून्य stutter और दूसरे मोबाइल गेम से तुलना का निर्णय उसी फ़ोन पर एक जैसे route, quality और तापमान में दोनों builds के नाप से होगा। मौजूदा overlay में वे counters और export पहले से हैं।

## मूल ऑडिट और पहला सुधार

**मुख्य नतीजा।** पैराशूट खोलने, इमारतों की डिटेल चालू करने, ज़मीन के कॉन्टैक्ट शैडो चुनने और नज़दीकी लूट का संकेत दिखाने में दोहराया काम मिला। इसी काम को हटाया गया। नीचे दिए A/B परीक्षण इन रास्तों की लागत दिखाते हैं। Snapdragon 680 / Adreno 610 की रिकॉर्डिंग उपलब्ध नहीं थी, इसलिए पूरे मैच में सबसे बड़ी अटकन की वजह, स्थिर FPS और वास्तविक GPU ड्रॉ की कमी अभी निर्धारित नहीं हैं।

जाँचा गया आधार `sundamunda299-rok/Unity-Game-Aris` की `main` पर `c6025c08445f9373d4bb8b9110ada6559004fb37` था। GitHub और Cloudflare से जुड़े Codespace के मूल checkout दोनों का HEAD मिलाया गया। जाँच के लिए पढ़ी गई सामग्री में 160 C# फाइलें, 15 scenes, 120 prefabs, 363 materials, 25 ShaderLab shaders, 6 shader graphs, बिल्ड की scene सूची और Android runtime के बजट शामिल थे। किसी पुराने PR के FPS या draw-call आँकड़े इस्तेमाल नहीं हुए।

## पहले और बाद का हिसाब

| जगह और परीक्षण | पहले | अब | माप का अर्थ |
|---|---:|---:|---|
| पैराशूट की 9 अगली और 5 पिछली रस्सियाँ | 14 MeshRenderers, 14 material slots | संयुक्त mesh उपलब्ध होने पर 1 renderer, 1 slot | एक खुले पैराशूट पर 13 कम renderer, यानी 92.9%। कई passes और GPU instancing होने के कारण इसे 13 बचे GPU draws नहीं मान सकते। |
| सबसे बड़े authored समूह के बराबर 11 roots, लगातार 30 frames में बजट अस्वीकृत | 330 बार `activeSelf` पढ़ा | 0 | असली स्टेजिंग C# को गिनती करने वाले Unity stand-ins पर चलाया। किसी अस्वीकृत frame में visual बदला नहीं। |
| उन्हीं 11 roots की पूरी वापसी, पहले एक बार retirement अस्वीकृत | 78 बार `activeSelf` पढ़ा | 12 | हर स्वीकृत कदम पर अधिकतम एक root हटा। दूसरे दौर में खिलाड़ी वापस आने का केस भी जाँचा। |
| संपर्क-छाया के अगले दो raycast चुनना, 96 पंजीकरण स्लॉट | अलग से 96 या 192 स्लॉट जाँच | अलग से 0 | चुनाव उसी visibility loop में हो गया। वर्गीकरण और draw के अपने loops बाकी हैं। किरणों की सीमा अब भी 2 प्रति frame और एक subject के लिए 4 प्रति सेकंड है। |
| स्थिर बंदूक के पास 10,000 HUD polls, warmup के बाद | 2,240,000 managed bytes | 0 managed bytes | समान Mono runtime पर असली hint विधि और registry accessor, नियंत्रित Unity/UI stand-ins। दोनों में टेक्स्ट `GUN NEARBY  Test  4m  AHEAD` था। सामान्य खेल में यह poll 1.25 सेकंड पर होता है। |
| पूरे Android frame के draws, batches, SetPass, GC bytes और p95/p99 | डिवाइस रिकॉर्डिंग उपलब्ध नहीं | डिवाइस रिकॉर्डिंग उपलब्ध नहीं | नई capture रिपोर्ट समर्थित counter से औसत SetPass भी देती है। अनुपलब्ध counter के लिए `n/a` है। |

## मैप की मौजूदा बनावट और बदलाव

चार terrain tiles वाले मुख्य world के अलावा build में एक loading scene, 12 district detail scenes और Forest Lookout का एक detail scene है। कुल 13 detail scenes में 94 staged roots हैं, प्रति scene 1 से 11। दो अलग पैमानों पर काम होता है। Streamer का 256 मीटर spatial index पास के **authored क्षेत्रों** को खोजता है। ज़मीनी हथियार 64 मीटर की अलग candidate grid और सीमित पुनःप्रयोग pool का उपयोग करते हैं। हर district को बराबर आकार के 256 मीटर चौकोर में लोड करने का अनुमान गलत होगा।

मुख्य scene में detail लोड करने का margin 90 मीटर और वापस हटाने का margin 170 मीटर है। दोनों दूरियाँ district के किनारे से गिनी जाती हैं। अलग दूरी रखने से सीमा के पास खड़े खिलाड़ी के लिए बार-बार अदला-बदली कम होती है। दूर से दिखाई देने वाली इमारतों के लिए स्थायी silhouettes और HLOD मौजूद हैं। Android में साझा gate भारी काम को बाँटता है, एक समय में एक scene operation चलता है और constrained device के लिए speculative cells की मौजूदा सीमा दो है। Physics proxies detail की दृश्य अदला-बदली से अलग हैं।

पहले nearest root खोजने के बाद gate से बजट माँगा जाता था। भीड़ वाले frame में gate मना कर देता, फिर अगले frame वही खोज दोहरती। अब gate अनुमति दे तभी निकटतम root खोजा जाता है और इस खोज का समय भी मापा जाता है। हटाते समय पिछला index याद रहता है। पहले proxy दिखता है, फिर असली detail हटती है। खिलाड़ी के वापस आने पर निकटतम detail दोबारा प्राथमिकता लेती है। इस बदलाव के लिए scene, cell सीमा, इमारत की दूरी या collision बदलने की ज़रूरत नहीं पड़ी।

## पेड़-पौधे, इमारतें और बाकी रेंडरिंग

| हिस्सा | वर्तमान डेटा और निर्णय |
|---|---|
| झाड़ियाँ और terrain detail | 20 detail prefabs में प्रति prefab एक material slot है, shadow casting बंद है, कुल 10 अलग material references हैं। `Bush_Red.mat` में instancing चालू है। इन prefabs की संख्या अपने आप frame की draw count नहीं बताती। |
| पेड़ और terrain | कमजोर GPU के मौजूदा Android रास्ते में सामान्य detail range अधिकतम 80 मीटर, पेड़ों का billboard transition अधिकतम 85 मीटर और 4–6 GB पर सामान्य tree range अधिकतम 600 मीटर है। Runtime समर्थित terrain पर instanced rendering लगाता है। दृश्य दूरी, पेड़ों की संख्या और collision को इस बदलाव में और घटाया नहीं गया। |
| इमारतें | 22 मौजूदा baked HLOD समूहों के 71 सदस्यों में 243 source material slots हैं। पूरा fallback दिखने पर उनके संयुक्त proxies में 118 slots हैं। यह पहले से मौजूद विन्यास है। मिश्रित detail, कैमरा और वास्तविक shadow passes के अनुसार frame का खर्च बदलता है। |
| किरदार, गाड़ियाँ और लूट | संपर्क-छाया के quads साझा instanced draw में जाते हैं। नया चयन समान deadline पर पुराने slot order को मानता है। चलती गाड़ी के wheel-plane और हवा में shadow छोड़ने का व्यवहार सुरक्षित है। दृश्यता, छाया और raycast की दूरी वही है। |
| पैराशूट | एक ही rig से जुड़ी 14 स्थिर रस्सियों के लिए वही cylinder geometry, स्थान, rotation, मोटाई, material और shadow settings संयुक्त mesh में रखे हैं। Android पर flight के मौजूदा prewarm में यह mesh तैयार होता है और अगले canopy में पुनः काम आता है। यदि built-in mesh को जोड़ना सम्भव न हो तो 14 असली रस्सियाँ दिखती हैं। |
| UI / GC | पहले `IEnumerable` से pickup registry पढ़ने पर enumerator box होता था। अब उसी HashSet का value-type iterator मिलता है। HUD नाम, दिशा, पूरे मीटर और PICK स्थिति की पिछली values रखता है। दिखाई देने वाली value बदले तभी वह नया टेक्स्ट बनाता है। भरे inventory में crate का AMMO नाम बनाने वाला अलग रास्ता अभी allocate कर सकता है। |

## CPU, RAM और तापमान पर लिये गए निर्णय

Adreno 610 के लिए मौजूदा runtime अधिकतम 30 FPS चुनता है। इस लक्ष्य पर प्रति frame लगभग 33.33 ms मिलते हैं। अधिक लक्ष्य सेट कर देना इस बजट में काम पूरा होने का प्रमाण नहीं होता। मौजूदा runtime render scale, shadow दूरी, constrained tier पर दो cascades तक की सीमा और thermal pressure के अनुसार speculative streaming सँभालता है। AI के central scheduler, non-allocating physics queries, overflow पर सही परिणाम देने वाले fallback और pooled loot को पढ़कर उनकी मौजूदा सीमाएँ बरकरार रखी गईं। Diagnostic capture शुरू होने पर ही अतिरिक्त SetPass recorder चलता है और capture बंद होने पर dispose होता है।

## मुख्य इंजीनियर और को-पायलट की समीक्षा

| प्रस्ताव | समीक्षा में उठी बात | फैसला |
|---|---|---|
| मैप को और छोटे cells में तोड़ना | सबसे बड़े authored समूह में 11 roots हैं। बजट मिलने से पहले होने वाला scan मापने योग्य था। नया index हर district का शुरुआती काम और memory बढ़ाता। | मौजूदा grid रखी। बजट पहले जाँचा और retirement की प्रगति याद रखी। |
| सभी foliage materials या HLOD फिर से जोड़ना | छोटे पौधे पहले ही एक slot और बिना shadow हैं। HLOD baker पहले से समान opaque material के submeshes मिलाता है। | वास्तविक दोहराव वाले पैराशूट rig को जोड़ा। सामान्य foliage में नई draw-call बचत का दावा नहीं है। |
| कॉन्टैक्ट शैडो के raycasts घटाना | दो rays वाली पुरानी सीमा पहुँच और क्रम बनाए रखती है। महँगा अतिरिक्त काम उम्मीदवारों की दोबारा खोज था। | उसी scan में सबसे पहले आने वाली दो deadlines चुनीं। स्वतंत्र तुलना में बराबर deadlines और अयोग्य slots सहित 4,88,280 छोटे विन्यासों में चयन समान रहा। |
| HUD को और धीमी दर से अपडेट करना | स्थिर संकेत में भी बार-बार text और iterator बन रहे थे। दर घटाने से खिलाड़ी को PICK संकेत देर से मिलता। | मौजूदा 1.25 सेकंड दर और संकेत की सटीकता रखकर स्थिर स्थिति का allocation हटाया। |

## सत्यापन और बचा हुआ डिवाइस माप

- Codespace में Unity 6000.3.26f1 के compiler और project द्वारा बनाए गए assembly references से बदले runtime और Editor assemblies compile हुए। `UNITY_ANDROID` तथा बिना `UNITY_EDITOR` वाले runtime स्रोत भी compile हुए। यह अलग Android player build या IL2CPP device run नहीं है।
- `Tools/Validation/ChunkVisualStageBudgetTests.cs` को आधार revision और बदली `AarisChunkVisualStage.cs` के साथ अलग-अलग C# executables में चलाया गया। ऊपर के 330 → 0 और 78 → 12 इन्हीं runs के हैं। निकटतम root, proxy का क्रम, denied frames और लौटते खिलाड़ी की स्थिति पर assertions पास हुए।
- Diagnostics और streaming admission की मौजूदा runnable C# जाँचें पास हुईं। Loot assets/renderer bindings, canopy prewarm, rope geometry, crate व्यवहार, additive streaming और build manifest की संबंधित जाँचें भी पास हुईं।
- पूरे hydrated प्रोजेक्ट की अस्थायी प्रति पर native Editor में world audit पूरा हुआ। 13 detail scenes, 94 staged roots और उनकी fallback bindings की जाँच पास हुई। 32 imported project shaders में shader errors शून्य मिले। अलग foliage जाँच के 20 source/math समूह भी पास हुए।
- उन्हीं 14 पुरानी रस्सियों और नए संयुक्त renderer को खाली scene में उसी unlit material और camera से 960 × 540 पर रेंडर किया। तीन कोणों पर पुरानी रस्सियों के प्रकाशित पिक्सेल 8,335, 8,674 और 7,940 थे। तीनों में लाल channel का अंतर 8/255 से अधिक वाले पिक्सेल शून्य थे। कुल 3,360 indices सुरक्षित रहे। यह रस्सियों के आकार और कवरेज की तुलना है। असली Android lighting और shadow pass का खर्च अलग माप है।
- Native diagnostics QA ने पुष्टि की कि पूरे frame का allocation counter bytes देता है। वाहन profiler का पुराना source test प्रति फाइल केवल एक marker मानता था। मौजूदा vehicle code में निर्माण और पुनःप्रयोग के अलग marker मिले। संशोधित test दोनों marker, उनके synchronous methods और release-build guards जाँचता है। तीनों marker tests पास हुए।
- Editor के software-rendered batch run में खाली कैमरा, 14 पुराने renderers, एक नया renderer और फिर पुराने/खाली नियंत्रण को क्रम से मापा। हर स्थिति के 15 नमूनों का median तीनों Render counters में शून्य रहा, जबकि कैमरे से रस्सियों के हज़ारों पिक्सेल पढ़े गए। इस setup से draw, batch और SetPass का उपयोग योग्य A/B नहीं मिला। तालिका में renderer/slot की गिनती इसी कारण दी गई है।
- मूल world में विमान से उतरकर ज़मीन तक का पूरा Play Mode परीक्षण भी शुरू किया गया। 400 सेकंड की सीमा में पहला प्रमाणित camera frame या सफल landing report नहीं मिली। Editor के QuickSearch index का exception लॉग में था। उससे timeout की वजह साबित नहीं होती। इस run से पूरे मैच के FPS या सफल landing का निष्कर्ष नहीं लिया गया। अलग, छोटे native Play Mode परीक्षण में गेम की असली canopy निर्माण विधि से imported कलाकृति खुली और production probe ने रस्सियों की संख्या, indices, bounds, shared material, shadows और colliders की जाँच पास की।
- फोन पर तुलना के लिए आधार और बदली build को एक ही Snapdragon 680 / Adreno 610 पर समान resolution, quality, battery/तापमान और camera route में चलाएँ। विमान से कूदना, पैराशूट खोलना, घने जंगल से गुजरना, district की सीमा दोनों दिशाओं में पार करना और loot के पास रुकना route में रखें। तीन उँगलियों से overlay खोलें। 20 सेकंड warmup के बाद 2 मिनट का capture तीन बार लें। लंबे thermal असर के लिए 20 मिनट वाला capture लें। दोनों builds के p95/p99, worst frame, 100 ms stalls, mean draws/batches, GC mean/peak और उपलब्ध CPU/GPU timings मिलाएँ। आधार build में SetPass capture के लिए Unity Profiler का वही Render counter चाहिए। सीमाओं के पास gameplay कैमरे पर detail, silhouettes और collision भी देखें।
