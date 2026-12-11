# Adreno 610 पर Aaris की परफ़ॉर्मेंस जाँच

11 दिसंबर 2026 · Unity 6000.3.26f1 · [PR #185](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/185)

Baseline `7f97857293be0e5fbd36e49c3d18bed3a327d270` था। बदलावों का परीक्षण `e7c79a7c83f896348ef9e347aa025e8c8511f6a4` पर किया गया। Codespace में 2,020 LFS फ़ाइलों के SHA-256 मिलाकर जाँच के लिए Unity प्रोजेक्ट तैयार किया गया।

## बदलाव

| जगह | पहले | बाद में |
| --- | --- | --- |
| Adreno 610 का world render scale | 1.00 से शुरुआत, बाद में adaptive | पहले world frame से अधिकतम 0.80 |
| Adreno 610 का MSAA और HDR | 2× MSAA, HDR On | एक sample, HDR Off |
| मुख्य लाइट की shadows | दो cascades, 4096 atlas, अधिकतम 120 m | एक cascade, 1024 atlas, अधिकतम 80 m। सॉफ्ट शैडो वाली दिशात्मक लाइट पर hard shadows |
| गाड़ी के आसपास के colliders | गाड़ी की support bounds बदलने पर खिलाड़ी के इलाके की भी पूरी दोबारा जाँच | अगले physics step से पहले गाड़ी के swept bounds वाले cells की जाँच। खिलाड़ी, इमारत और गाड़ी के पुराने pins तय समय पर साथ जाँचे जाते हैं |
| मोबाइल की performance capture | CPU, GPU, draw, batch, SetPass और GC counters | P50, triangles, shadow casters और sampled memory peaks भी। Capture खत्म करते समय सभी scene renderers की सूची लेने का काम हटाया |

`AarisMobileRuntime` world startup पर `AarisAdreno610RenderSettings` लागू करता है। मैच बंद होने पर scoped URP settings वापस आती हैं। `AarisVehiclePhysicsResidencyQA` ने पुष्टि की कि बदला हुआ `AarisNearbyColliders` चलती और pool से लौटती गाड़ी को अगले physics step से पहले असली floor collider देता है। `AarisMobilePerfOverlay` में नई read-only capture metrics जोड़ी हैं।

1080p पर 0.80 scale world render target के करीब 36% pixels बचाता है। 4096 से 1024 atlas करने पर अधिकतम texels 16 गुना कम होते हैं। ये render target के आकार से निकली गणनाएँ हैं।

## कोड और एसेट में क्या मिला

- Gameplay camera में depth copy, opaque copy और post-processing के overrides पहले से Off हैं। Gameplay का Coastal Water shader अपनी geometry और lighting इस्तेमाल करता है। पुराने demo water Shader Graph में scene texture inputs भी हैं।
- URP में SRP Batcher चालू है। `AarisTacticalBushScatter` और `AarisSubjectContacts` पहले से instanced draws इस्तेमाल करते हैं। Districts में authored LOD, दूर के silhouettes और पास की visual roots को अलग-अलग फ़्रेम में सक्रिय करने की व्यवस्था मिली। प्रॉप्स के कुछ समूह, झाड़ियाँ, ट्रेसर और वाहन की केबिन पहले से shadow pass से बाहर हैं।
- HUD में minimap, joystick, damage और elimination के लिए अलग canvas मिले। सामान्य मुकाबले का HUD pooled feedback इस्तेमाल करता है। घरों पर बदलाव existing colliders की residency तक सीमित हैं।
- बॉट director में दूरी के हिसाब से virtual bodies, dormant deadline queue और bounded wake work पहले से हैं। Stress test में 100 जीवित rivals दोनों revisions पर पूरे sample में रहे। Hot-path scan में collision queries प्रायः reusable buffers इस्तेमाल करती हैं। Buffer भरने पर कुछ combat और vehicle paths में allocation वाली fallback queries अब भी हैं।
- `AarisMobileShaderResidency` में पहले से सीमित runtime warm-up है। Android के driver पर shader के पहली बार इस्तेमाल का खर्च और frame deadline पर उसका असर मापना बाकी है।
- स्रोत के import settings में बड़े world textures के लिए mipmaps और चुनिंदा Android ASTC overrides मिले। विमान, पैराशूट और गाड़ी के engine loops compressed-in-memory हैं। TacticalSoldier का readable mesh runtime के कुछ pose और baking रास्तों में इस्तेमाल होता है। असली 4–6 GB फ़ोन की texture residency अलग माप है।

## Unity में Before और After

नीचे के frame intervals Linux Editor के 60 FPS लक्ष्य पर लिए गए। Compound, forest, road और driving वाले samples में gameplay और physics चलते रहे। दृश्य के बीच ली गई एकल software raster captures इन frame-time percentiles में शामिल नहीं हैं। Fight अलग Null graphics Play Mode run था। GC पूरी Unity Editor frame का है। एक ही route पर अलग asset residency, Editor काम और bot गतिविधि का असर इन मापों में आ सकता है।

| दृश्य | फ़्रेम पहले → बाद | P50 ms | P95 ms | P99 ms | अधिकतम ms | GC औसत B/frame |
| --- | --- | --- | --- | --- | --- | --- |
| कम्पाउंड, पैदल | 420 → 420 | 16.6654 → 16.6684 | 16.7310 → 16.7219 | 16.7621 → 16.7433 | 16.7977 → 16.7610 | 548.4 → 11,229.1 |
| जंगल, पैदल | 420 → 420 | 16.6647 → 16.6655 | 16.7286 → 16.7434 | 16.7515 → 16.7739 | 16.7633 → 18.2578 | 14,256.0 → 22,855.0 |
| सड़क | 420 → 421 | 16.6651 → 16.6659 | 16.7358 → 16.7378 | 16.7672 → 16.7568 | 16.7817 → 16.7686 | 13,606.5 → 22,277.0 |
| गाड़ी चलाना | 420 → 420 | 16.6677 → 16.6660 | 16.7405 → 16.7376 | 16.7612 → 16.7693 | 16.7751 → 17.1348 | 13,624.4 → 24,686.0 |
| 100 बॉट spawn वाला मुकाबला | 760 → 760 | 16.6693 → 16.6668 | 16.7332 → 16.7318 | 16.7492 → 16.7535 | 16.7738 → 16.7659 | 11,821.7 → 11,819.6 |

मुकाबले में सबसे बड़ी एक-frame GC allocation 36,534 से 27,278 bytes हुई। चलते हुए route के चारों software-Editor samples में औसत GC बढ़ी। Frame-time numbers 60 FPS pacing के पास रहे। फ़ोन पर lag की स्थिति और gameplay में 0 B/frame के लक्ष्य की पुष्टि बाकी है।

| दृश्य | Managed heap का peak bytes | Unity allocators का peak bytes | Unity reserved का peak bytes |
| --- | --- | --- | --- |
| कम्पाउंड | 554,348,544 → 545,611,776 | 1,054,934,927 → 1,071,343,948 | 1,338,396,672 → 1,356,181,504 |
| जंगल | 562,495,488 → 562,503,680 | 1,358,408,569 → 1,376,096,210 | 1,657,163,776 → 1,677,045,760 |
| सड़क | 575,254,528 → 583,188,480 | 1,440,280,031 → 1,457,859,835 | 1,726,369,792 → 1,746,251,776 |
| ड्राइविंग | 584,736,768 → 599,347,200 | 1,435,626,497 → 1,453,120,380 | 1,726,369,792 → 1,746,251,776 |
| 100 बॉट spawn वाला मुकाबला | 554,655,744 → 562,176,000 | 1,073,461,371 → 1,025,620,957 | 1,363,505,152 → 1,309,868,032 |

### ग्राफ़िक्स बंद रखकर उसी route की जाँच

दूसरी तुलना में दोनों revisions एक ही Linux Editor के `-nographics` मोड और एक जैसी URP settings पर चले। हर जगह 420 फ़्रेम दर्ज हुए। दोनों ड्राइविंग रन में गाड़ी 31 m से अधिक चली और अलग जगहों पर पहुँची। तालिका में दिया Physics P95 पूरे test window का है।

| दृश्य | P99 ms पहले → बाद | अधिकतम ms पहले → बाद | GC औसत B/frame पहले → बाद | Physics P95 ms पहले → बाद |
| --- | --- | --- | --- | --- |
| कम्पाउंड | 16.7508 → 16.7648 | 17.1740 → 16.7833 | 11,149.8 → 11,123.2 | 0.281 → 0.258 |
| जंगल | 16.7686 → 16.7884 | 19.2663 → 18.3862 | 10,301.9 → 10,644.9 | 0.301 → 0.293 |
| सड़क | 16.7571 → 16.7614 | 16.7860 → 17.2161 | 10,967.8 → 11,923.4 | 0.190 → 0.173 |
| गाड़ी चलाना | 16.7526 → 16.7638 | 16.7666 → 16.7758 | 10,252.3 → 11,008.0 | 0.317 → 0.209 |

Graphics बंद रखने पर औसत GC में पहले Editor route जैसी बढ़त नहीं दिखी। कम्पाउंड का एक-frame GC peak फिर भी 44,980 से 87,374 bytes हुआ। उस allocation का स्रोत अभी तय नहीं हुआ है।

## रेंडर और फ़ोन के माप

Unity Edit Mode में नए Adreno profile के साथ Clocktower कम्पाउंड और उसकी तरफ़ जाती सड़क के दो 960 × 540 असली scene screenshots जाँचे। दोनों में terrain, सड़क, इमारतें और पेड़ दिखे। PNGs Codespace के `/tmp` में हैं। चलते हुए वाहन का Play Mode screenshot अभी सत्यापित नहीं हुआ है।

Play Mode में सामान्य gameplay camera से हर पोज़ पर एक फ़्रेम पुरानी Adreno settings के साथ और एक फ़्रेम नई settings के साथ मापा। दोनों फ़्रेमों की camera position समान रही। पुराने URP मान test में फिर से लगाए गए और नए मान सीधे `AarisAdreno610RenderSettings` से आए। UnityStats और ProfilerRecorder के सभी पाँच counters मिले। ये 640 × 360 के Unity OpenGL software-rendered samples हैं। दोनों settings ने समान Linux Editor foliage और mesh settings इस्तेमाल कीं।

| दृश्य | Draw Calls पहले → बाद | Batches पहले → बाद | SetPass पहले → बाद | Triangles पहले → बाद | Shadow Casters पहले → बाद |
| --- | --- | --- | --- | --- | --- |
| कम्पाउंड | 582 → 472 | 533 → 429 | 191 → 126 | 1,878,567 → 1,769,125 | 104 → 55 |
| जंगल | 971 → 910 | 905 → 849 | 233 → 216 | 8,892,606 → 8,704,725 | 226 → 135 |
| सड़क | 535 → 498 | 484 → 452 | 138 → 134 | 1,872,987 → 1,818,375 | 86 → 52 |
| गाड़ी चलाना | 493 → 476 | 452 → 435 | 135 → 128 | 1,947,891 → 1,901,992 | 69 → 52 |
| 100 बॉट spawn वाला मुकाबला | 1,369 → 1,264 | 1,241 → 1,138 | 343 → 275 | 6,989,779 → 6,858,497 | 109 → 47 |

मुकाबले के render sample वाले मैच में 100 बॉट spawn हुए। दोनों कैमरा फ़्रेमों के लिए मुकाबला एक ही स्थिति पर रोका गया। उस समय 90 बॉट ज़िंदा थे, तीन बॉटों की close rigs सक्रिय थीं और खिलाड़ी पाँच बार असली combat damage ले चुका था। ऊपर दिया 100-बॉट CPU sample अलग soak run से है।

कम्पाउंड के sample में Draw Calls करीब 19% और SetPass करीब 34% कम हुए। जंगल में 910 draw calls और लगभग 87 लाख triangles अब भी दर्ज हुए। Android का device-specific foliage budget इन Editor samples में लागू नहीं था। पूरे मुकाबले के लगातार rendered frame times और Snapdragon 680 पर GPU time, frame pacing, RAM व thermal throttling की स्थिति अभी मापी नहीं गई है।

## चेक और Codespace

- 1,278 Python tests, mobile scene review और GitHub के सात PR workflows पास हुए। C# के controlled diagnostics और native work fixtures भी पास हुए।
- Unity के native render-profile restore, streamed vehicle physics और combat soak पास हुए। दोनों revisions में तीन मैच चले और दो restart पूरे हुए। अलग stress window में 100 जीवित rivals अंत तक रहे।
- Android GLES3x और Vulkan के लिए 290 native shader programs बिना error या warning compile हुए। इनमें terrain/grass के 26, SpeedTree के 128, TacticalSoldier के 120, supply smoke के 8 और HUD के 8 हैं। TacticalSoldier के 60 ordinary/instanced payload pairs अलग मिले। Unity के आधिकारिक Android Build Support module को अस्थायी Editor कॉपी में लगाकर TacticalSoldier, HUD और smoke की repository वाली मूल C# checks भी पास हुईं।
- गाड़ियों की production material QA ने GLES3x और Vulkan पर 80 और shader programs compile किए। Shader compiler और native validation में errors और warnings शून्य रहे।
- 38 पहले से मौजूद स्थानीय फ़ाइलों के SHA-256 और mode फिर से मिलाए गए। इस जाँच में मूल checkout का `HEAD` baseline revision पर रहा।

PR ड्राफ्ट है। पाँच Play Mode दृश्यों के render counters उपलब्ध हैं। वास्तविक stutter के लिए लगातार rendered frame-time trace और कम्पाउंड में बढ़े GC peak का allocation source अभी बाकी है। `main` में मर्ज और उसी commit पर Codespace sync बाकी हैं।
