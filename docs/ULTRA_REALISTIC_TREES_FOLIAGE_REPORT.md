# Aaris में पेड़, पत्ते, छाल और जड़ों की घास

**2 दिसंबर 2026** · Unity 6000.3.26f1 और URP 17.3 · जाँच का शुरुआती Git revision `9df2a0986845`

## मौजूदा जंगल की जाँच

चारों 1 किमी TerrainData टाइलों के असली Unity बाइनरी, उनकी tree और detail prototype सूचियाँ, SpeedTree prefab के mesh और LOD संदर्भ, मटेरियल, alpha mip, छाया और शेडर पास पढ़े गए। Conifer, Cypress और Pine A–D की छह प्रजातियाँ Terrain में पेंट की गई हैं। DeepForestPine वाला सातवाँ prefab Pine D के चार LOD mesh साझा करता है और उसे भी छाल व पत्तों के साझा शेडर का सुधार मिलता है। जड़ की घास का बेक नीचे दर्ज Terrain में पेंट किए गए पेड़ों पर लागू है।

| टाइल | Terrain में पेड़ | Detail prototype प्रविष्टियाँ | जड़ के पास बदले मूल टेक्सेल |
| --- | ---: | ---: | ---: |
| 1_1 | 374 | 24 | 19,152 |
| 1_2 | 618 | 24 | 31,687 |
| 2_1 | 519 | 28 | 23,970 |
| 2_2 | 428 | 26 | 19,805 |
| **कुल** | **1,939** | **102** | **94,614** |

सभी detail prototype प्रविष्टियों में instancing का विकल्प चालू है। मौजूदा grass, fern, shrub और heather prefabs TerrainGrass शेडर के साथ काम करते हैं। चारों टाइल पर Terrain का draw-instanced विकल्प भी चालू है। पेड़ों के चार LOD में तीन 3D स्तर और आखिरी billboard है। पहले दो स्तर shadow cast करते हैं। आखिरी दो स्तर shadow receive करते हैं। ज़मीन की ऊँचाई, tree और detail instance data, prefab, collider और सभी mesh संदर्भों के बाइट सुरक्षित हैं।

## लीड और को-पायलट की समीक्षा

- **लीड** ने ऊपरी पत्तों में हल्की धूप, निचले गुच्छों में गहरा हरा, तने की दरारों में राहत और जड़ के पास घास जैसी टूटती हुई किनारी प्रस्तावित की।
- **को-पायलट** ने terrain detail का इंडेक्स जाँचा। जड़ों वाले 1,001 अलग detail patches खाली थे। वहाँ instanced grass लगाने से भी अतिरिक्त patch और prototype batches सक्रिय हो सकते थे। दोनों ने मौजूदा Terrain layers की blending में जड़ की घास बेक की। ढलान पर असर Terrain की सतह का अनुसरण करता है।
- **को-पायलट** ने पाया कि Forward pass जड़ की ऊँचाई को vertex color के नीले चैनल में लिख रहा था। DepthNormals में उस चैनल में मूल AO बचा था। दोनों अब rest pose से एक ही contact value और bark normal strength निकालते हैं।
- **लीड** ने 3D और billboard के मूल एटलस सुरक्षित रखते हुए साझा पत्ती रंग और रोशनी चुनी। **को-पायलट** ने दूर के shader की लागत सीमित रखने को कहा। आखिरी 3D स्तर और billboard की लाइटिंग मुख्य रोशनी के कोण की संक्षिप्त गणना इस्तेमाल करती है। कैमरा-आधारित rim पास की पत्तियों में सक्रिय है।

## पत्तों और तनों का नया रूप

**पत्तों में प्राकृतिक फ़र्क।** हर पेड़ के स्थिर विश्व X/Z से एक टोन बनता है। उसका मिश्रण 62% पेड़ का अपना टोन और 38% जंगल के हिस्से का टोन है। पास की टहनियों के स्थिर anchor और ऊँचाई से रंग थोड़ा बदलता है। इस नज़दीकी बदलाव का असर 35 से 75 मीटर के बीच धीरे-धीरे घटता है। हवा का vertex animation उसी SpeedTree geometry और shared sway से चलता है। लहराते पत्तों के साथ उनका lighting normal भी घूमता है।

**पत्तों के किनारे और छनती धूप।** उसी alpha texel की coverage से दिखाई देने वाले पतले किनारे को हल्की सुनहरी रोशनी मिलती है। मूल alpha clip 0.3333 और importer की mip coverage 0.5 है। Forward और GBuffer में effect सूर्य की दिशा, उसके रंग और पहले से गणना किए हुए shadow attenuation से चलता है। सूत्र में छनती रोशनी की सामान्यीकृत तीव्रता 0.40 के भीतर है। दूर का billboard और आखिरी 3D LOD एक ही मूल टोन और संक्षिप्त लाइटिंग गणना इस्तेमाल करते हैं। छह billboard मटेरियल उसी शेडर और अपनी प्रजाति के दूर वाले hue व subsurface मान इस्तेमाल करते हैं। एटलस का मूल रंग, प्रतिरूप और crossfade संरचना अपनी जगह हैं। कैमरा, LOD bias, आकार और स्क्रीन पर पेड़ की ऊँचाई मिलकर billboard बदलने की दूरी तय करते हैं।

**छाल में खुरदरापन।** मौजूदा normal map की lateral detail को तने पर 1.29 गुना किया है। यह ताकत जड़ के पास धीरे-धीरे 1.09 गुना तक आती है। कम smoothness से चमक कम और दरारें अधिक साफ़ दिखती हैं। उसी packed AO से तने की दरारों में धुंधला हरा-भूरा रंग आता है। नीचे का contact लगभग 1.3 मीटर में घटता है। तने के ऊपर canopy AO मौजूदा vertex AO में जुड़ता है और अधिकतम 18% तक उसे कम करता है।

## जड़ों की घास और मिट्टी

हर पेंट किए गए पेड़ की स्थिति और चौड़ाई से अधिकतम 2.3 मीटर में घास और मिट्टी की अनियमित आकृति बेक की गई। बीच में मिट्टी का गहरा रंग है। किनारों पर पहले से मौजूद Grass_B, हीदर या मॉस की परत छिटके गुच्छों जैसी दिखती है। पानी वाली layer का वज़न सुरक्षित है। टाइल के किनारे पर पड़ने वाला बेक पड़ोसी टाइल पर भी जारी रहता है। जड़ के सामने पहले से उगी Terrain detail वाली घास अपनी जगह है। नया असर सतह पर बेक की गई घास है और उसकी ऊँचाई शून्य है।

प्रत्येक 2,048 × 2,048 RGBA control texture में उन्हीं चार चैनलों के बीच पूर्णांक weights बदले गए। एक चैनल से जितना weight घटा, उतना उसी texture के दूसरे चैनल में बढ़ा। स्वतंत्र बाइनरी जाँच में सभी 8 textures के 96 mip स्तरों में हर RGBA समूह का कुल weight और शून्य-वज़न वाला क्षेत्र समान मिला। केवल control pixels बदले। चारों TerrainData assets का फ़ाइल आकार समान है और 1,939 में से हर जड़ के पास कम से कम एक बदला texel मिला। कुल बदले mip-0 texels चारों टाइलों के लगभग 0.564% हैं।

बेक को दोहराने के लिए शुरुआती revision और उसके Git LFS assets वाले Unity project को `--source` दें। `Tools/MapBuild/tree_root_cover.py` को चलाकर अलग `/tmp` फ़ोल्डर में `--output` दें। स्क्रिप्ट input के SHA-256 और मूल बाइट जाँचती है और बेक किए हुए project पर दोबारा वही रंग जमा करने से रोकती है।

## Adreno 610 पर लागत का हिसाब

| लागत | इस बदलाव का व्यवहार |
| --- | --- |
| घास और जड़ | 0 नए GameObjects, renderer, मेश, triangle, collider, draw slot, sampler या Terrain pass |
| Terrain मेमोरी | वही आठ control textures, वही dimensions और mip count |
| पेड़ | वही mesh, material slot, shader pass, alpha cutoff और shadow-caster LOD |
| शेडर गणना | पास की पत्तियों, छाल और billboard में सीमित गणित। वही रंग, alpha, normal और AO के texture reads इस्तेमाल होते हैं। Billboard पर साझा रोशनी का थोड़ा अतिरिक्त गणित है। |
| GPU instancing | सभी 28 tree मटेरियल में instancing variant चालू है। छह शेडर पास instancing के साथ बने हैं। वास्तविक batches की संख्या Unity और डिवाइस पर Frame Debugger से देखी जाती है। |

एक उदाहरण में, अगर कैमरे के पास 120 पेड़ एक ही mesh, material, LOD और pass साझा करें और backend प्रति draw 50 instances रखे, तो कम से कम `ceil(120 / 50) = 3` draws लगते हैं। अलग टाइल, submesh, shadow cascade या crossfade में असली संख्या बदल सकती है। 960 × 540 दृश्य में 30% स्क्रीन पर औसतन तीन पत्ती कार्ड हों, तो लगभग 4.67 लाख fragment candidates प्रति फ्रेम बनते हैं। Alpha test से कटने वाले हिस्से में भी पहले alpha पढ़ना पड़ता है। इसलिए इस बदलाव में कार्डों का क्षेत्र, संख्या और alpha threshold वही रखा गया है।

## सत्यापन

- **असली Unity रेंडर।** Unity 6000.3.26f1 और OpenGLCore में चारों टाइलें लोड हुईं। Pine B के पास एक ही world point `(417.577, 27.009, -350.023)` और वही कैमरा सेटिंग लगाकर पहले और बाद के चार 800 × 450 दृश्य देखे गए। पत्तों, छाल, जड़ की सतह और दूर के जंगल वाले नए दृश्यों में बदलाव सूक्ष्म था। चारों फ़्रेम में magenta shader-error रंग वाले पिक्सेल की जाँच शून्य रही।
- **नेटिव शेडर कंपाइल।** Unity में C# errors 0 और shader errors 0। ForwardLit, ShadowCaster, DepthOnly और DepthNormals के OpenGLCore, GLES3x और Vulkan में leaf, bark और billboard के **108 variants** compile हुए। Unity ने मौजूदा `AarisCanopyTangentOS` और `AarisCoherentTreeSway` के लिए 72 संभावित uninitialized-value warnings दर्ज कीं। यह Editor shader bytecode जाँच है। Android Player build और वास्तविक फोन की frame pacing की जाँच बाकी है।
- **स्रोत और बाइनरी।** Foliage के 20 स्रोत व गणित जाँच समूह, 16 संबंधित regression tests, बदले C# और Python की syntax जाँच और स्वतंत्र 896 shader preprocessor संयोजन पास हुए। GitHub से चारों नए LFS payload अलग cache में फिर डाउनलोड किए गए और सभी के SHA-256 तथा size मिले।
- **GitHub जाँच।** पेड़, LOD, सड़क clearance और foliage static QA पास हुए। Map Explorer का `Flying camera controller remains` assertion शुरुआती `9df2a0986845` checkout पर भी उसी लाइन पर विफल हुआ। सक्रिय Unity दृश्य और validator फ़ाइल इस बदलाव की diff से बाहर हैं। [Map Explorer run](https://github.com/sundamunda299-rok/Unity-Game-Aris/actions/runs/46804406358)

Snapdragon 680 और Adreno 610 के वास्तविक फोन पर Frame Debugger और frame-time का माप बाकी है। समान resolution, graphics API, पैदल रास्ते, कैमरा और तापमान पर p95 और p99 frame time, GPU time, PSS और instanced draw count अगली माप के मान हैं। 60 FPS का फ्रेम बजट 16.67 ms है और 30 FPS का 33.33 ms है।

## फोटो के दो दौर और स्वतंत्र समीक्षा

1. **पहले–बाद का सुधार दौर।** Pine B के पत्तों, छाल, जड़ और दूर के जंगल की चार समान कैमरा सेटिंग में पहले और बाद के कुल आठ Unity फ़्रेम लिए गए। दोनों समीक्षकों को छाल की दरारें हल्की गहरी दिखीं, जड़ मिट्टी में बैठी हुई लगी और पास की हरी परत अनियमित घास जैसी दिखी। पत्तों का पहला दृश्य दूर था, इसलिए को-पायलट ने उनकी किनारी और छनती रोशनी के लिए नज़दीक से तस्वीर माँगी।
2. **अपग्रेड के बाद कैमरा सत्यापन।** लीड ने उसी Terrain में लगे Pine B को सामने और पीछे की धूप में क़रीब से रेंडर किया। आसमान के सामने टहनियों और पत्तियों के गुच्छों की खाली जगह साफ़ दिखी। पीछे की धूप में किनारी का हल्का ऑलिव रंग दिखा और सामने की धूप में छाल की बनावट पढ़ी जा सकी। 26, 74 और 156 मीटर के तीन फ़्रेम में जंगल की हरी और भूरी टोन एक ही रंग-पट्टी में रही। पाँचों नए फ़्रेम के हर पिक्सेल की जाँच में shader-error magenta शून्य था। दोनों समीक्षकों ने मौजूदा foliage ट्यूनिंग को मंज़ूरी दी।

दूसरा दौर Unity 6000.3.26f1 के OpenGLCore और llvmpipe पर चला। कैमरा चलाते हुए LOD संक्रमण और फ़ोन पर वास्तविक GPU instancing batches, frame time और RAM का माप बाकी है। सभी मूल Unity PNG Codespace के `/tmp` में हैं।

लाइव Codespace में चारों TerrainData payload के SHA-256 और आकार GitHub के LFS रिकॉर्ड से मिले। स्वतंत्र रूप से दोहराई गई 20 foliage जाँचें, 3 wind variant tests और 10 tree prefab व clearance tests पास हुए।

## Unity संदर्भ

- [SpeedTree की LODGroup और Terrain trees](https://docs.unity.com/en-us/engine/6000.3/manual/creating-environments/script-terrain/terrain-trees/terrain-tree-lod)
- [GPU instancing और SRP Batcher](https://docs.unity.com/en-us/engine/6000.3/manual/analysis/graphics-performance-profiling/reduce-draw-calls/gpuinstancing/gpu-instancing-enable)
- [SpeedTree के LOD import विकल्प](https://docs.unity.com/en-us/engine/6000.3/manual/creating-environments/script-terrain/terrain-trees/speed-tree/class-speed-tree-importer/speed-tree-importer-model)
