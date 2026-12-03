# ARIS घर और बिल्डिंग अपग्रेड

3 दिसंबर 2026 · [PR #78](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/78)

## रिलीज़ की स्थिति

`main` का शुरुआती commit `352c613` और इस समीक्षा का शुरुआती Draft `a38bea6` है। 11 आवासीय जिलों में प्रतिनिधि exterior और interior कैमरों की समीक्षा हुई। स्वामी के निर्देश पर PR के उपलब्ध बदलाव `main` में मर्ज किए जा रहे हैं। पूरे मैप की दृश्य स्वीकृति, Snapdragon 680 की तुलना और अंतिम फ़ोटो ZIP लंबित हैं।

## फ़ोटो राउंड और दोनों समीक्षकों के फैसले

| राउंड | को-पायलट की आपत्ति | मेन आर्किटेक्ट का सुधार या फैसला |
| --- | --- | --- |
| Old Village केबिन का सामने का हिस्सा, दीवार, नींव और अंदर का कमरा | ऊपर छत की धारियाँ और नीचे हल्की पट्टी दोहराती हैं। नई फ़ोटो में लकड़ी के फ़र्श की दिशा, गहरे खिड़की के किनारे और दिख रहे दोनों ओर ज़मीन से संपर्क साफ़ है। | PR का दिशात्मक लकड़ी फ़र्श रखा। सीढ़ी के material की दूसरी trial के बाद भी केबिन के लकड़ी फ़र्श के नमूने की चमक समान रही। छत की दोहराती बनावट आगे की समीक्षा में रहेगी। |
| EasternPort और Valley में entry, सीढ़ियाँ और ऊपरी कमरा | सीढ़ी के नीचे की छाया में कई तल मिलते थे। खुली side windows के पास फ़र्श पर स्थानीय daylight कम दिखती है। | छह समान कैमरा फ़्रेम में साझा Trim का diffuse fill `0.09` से `0.11` जाँचा। EasternPort stair के चुने क्षेत्र की 8-bit luma `58.02 → 61.28` और Valley में `58.20 → 61.46` हुई। को-पायलट को nosing और riser ज़्यादा स्पष्ट मिले और उसने इसे Draft में रखने की सहमति दी। वास्तविक खिड़की की जगह से बेक्ड फैलाव और upper landing की समीक्षा अभी बाकी है। |
| EasternPort घाट का crosshead और रैंप | शुरुआती PR में घाट गैरेज से दूर किया गया था। उसके सिरे पर पुरानी ऊपर और नीचे की सतहें फिर भी 80–80 m² में एक ही तल पर थीं। | एक जुड़े हुए deck footprint और world-scale UV से overlap हटाया। समान पोज़ वाली `main` और अपडेट की फ़ोटो में पुराना रैंप घर की दीवार में जाता है और नया रैंप दोनों इमारतों के बीच से निकलता है। नए crosshead की सतह लगातार दिखी। Unity में रैंप, सीधा deck और crosshead पर 2,870 MeshCollider support raycasts पास हुए। |
| FreightDistrict के दो गोदाम और SouthernAirfield का गोदाम | बारीक टाइलिंग से smooth plaster का दाना मिट रहा था। घिसे प्लास्टर की पहली trial में वही लाल-भूरे धब्बे कतार में दोहराए और दूर से दिखे। | घिसे प्लास्टर को अस्वीकार किया। मूल texture को मौजूदा slot में लगभग 1.9 m प्रति tile पर जाँचा। Freight क्लोज़-अप के चुने दीवार क्षेत्र की luma `σ 0.67 → 1.32` हुई। दोनों Freight गोदामों और SouthernAirfield के गोदाम पर चौड़े और नज़दीकी एंगल देखे गए। चमकीली नींव की पट्टी और उसके नीचे की terrain clearance अलग जाँच में हैं। |
| शेष आठ जिले | अलग-अलग जगहों पर गहरी खिड़कियाँ, चौखटें और छत के किनारे साफ़ दिखते हैं। कई कमरों में गहरा ceiling और दीवार-फ़र्श के बीच कम contrast लौटते हैं। | आठ जिलों के exterior और entry के 16 फ़्रेम लिए। CanalMarket, ClockTowerTown, CoastalHamlet, FreightDistrict, HighlandObservatory, LakesideHamlet, NorthernRidgeTown और SouthernAirfield शामिल हैं। ये आठ जोड़े तीन दो-मंज़िला recipes के हैं। CanalMarket और NorthernRidge में खिड़की के पास कम रोशनी दिखी। ClockTowerTown, HighlandObservatory और LakesideHamlet में प्रवेश से पहला पायदान और landing धुँधले हैं। अलग-अलग घरों, single-storey recipes, slopes, और चलते खिलाड़ी के sightlines की पूरी स्वीकृति लंबित है। |

Old Village और Valley की पहले से प्रकाशित मूल फ़ोटो `352c613` से हैं। इस सत्र में EasternPort और गोदामों के नए कैमरा शॉट्स लिए गए। [पुरानी मूल फ़ोटो](https://github.com/sundamunda299-rok/Unity-Game-Aris/releases/tag/architecture-photos-20261203)

## मोबाइल बजट के लिए चुनी गई तकनीक

- 83 authored घरों में पाँच shared materials और आठ textures का इस्तेमाल हुआ है। दीवारों पर plaster और दिशात्मक लकड़ी की बनावट, खिड़कियों और दरवाज़ों में वास्तविक गहराई और कोनों पर vertex रंग से contact shading बनाई गई। सजावटी foundation course और फ़र्श के slab में 16 mm अलगाव है।
- सीढ़ियों की हल्की fill मौजूदा material uniform में है। गोदाम के plaster में मौजूदा opaque BaseMap और उसी shader की UV scaling इस्तेमाल हुई। इन दोनों संशोधनों के अतिरिक्त material slots, texture lookups और render passes की संख्या शून्य है।
- घाट में एक opaque submesh है। नया mesh 820 से 780 vertices और 410 से 394 triangles पर आया। 16,384 footprint samples में पुराने घाट पर 355 बिंदुओं पर दोहरी सतह मिली। नई सतह पर दोहरा coverage और footprint के अंदर खुले बिंदु शून्य रहे। Mesh GUID, बाहरी bounds, रैंप के जुड़ाव और UV को अलग से सत्यापित किया गया।
- Draft में छह runtime placements लौटे हैं। इसलिए per-house triangle बजट के साथ scene के कुल active renderers, CPU/GPU frame time और Android memory को भी target phone पर मापना है।

## सत्यापन

| जाँच | साक्ष्य |
| --- | --- |
| नया Unity कैमरा राउंड | अपडेट के अलग-अलग चरणों में 52 वैध native PNG बने। `main` से EasternPort के रैंप और crosshead के दो समान-पोज़ baseline फ़्रेम भी बने। पुराने घरों के आठ baseline फ़्रेम की कतार का पहला subject active mesh की जाँच पर रुका। कैमरे Unity 6000.3.26f1 और OpenGLCore llvmpipe में चले। |
| source tests | घर, settlement expansion, facade, Android house shader और native district partition की 36 जाँचें पास हुईं। |
| इस सत्र की 83 घरों की traversal | वास्तविक saved collision meshes पर 3,117 Unity checks पास हुए। 606 walking runs, 973 window jumps और 21,900 clearance samples में failures शून्य रहे। |
| पहले दर्ज सामान्य मैच | PR में Unity Play Mode पर 99 घर, पाँच runtime towers और 100 चलते प्रतिद्वंद्वी दर्ज हैं। |
| इस सत्र के Android shader variants | GLES3 और Vulkan के 340 प्रोग्राम Unity में दोबारा compile हुए। Shader failures, warnings और Unity compile errors शून्य रहे। 83 घर, पाँच shared materials और आठ textures की native asset जाँच भी पास हुई। |
| Snapdragon 680 और Adreno 610 | फ़ोन का रनर या on-device प्रोफ़ाइल उपलब्ध नहीं है। समान route, graphics API, quality, render scale और 100 bots पर CPU/GPU frame time, p95/p99, memory, batches और गरम होने के बाद FPS की तुलना बाकी है। |

## GitHub और Codespace

GitHub sign-in के बाद वही मौजूदा Codespace खुला और Cloudflare से `/workspaces/Unity-Game-Aris` में कमांड सफल रही। सक्रिय checkout में foliage ब्रांच के असंबंधित स्थानीय edits मौजूद थे। Unity परीक्षण अलग `/tmp` प्रोजेक्ट कॉपियों में किए गए।

सीढ़ियों का material, गोदाम का UV सुधार और घाट का generator इस PR में हैं। गेम में बेक की हुई घाट asset पहले से मोड़े गए 820 vertices और 410 triangles वाले mesh का उपयोग करती है। 780 vertices और 394 triangles वाली नई mesh Codespace की समीक्षा कॉपी में सत्यापित है। canonical GitHub repo में Codespace खाते का access स्तर read है और नए LFS object का upload अस्वीकृत हुआ। मालूम mesh SHA-256 `313e117c9b11a0a771efb0bc384b604f003e4dfc03c658d37ab293f1cb9831bd` है। फ़ोटो और test logs Codespace की निजी समीक्षा में हैं।
