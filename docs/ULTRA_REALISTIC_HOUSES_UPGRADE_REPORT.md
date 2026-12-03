# ARIS घर और बिल्डिंग अपग्रेड

3 दिसंबर 2026 · [Draft PR #78](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/78)

## रिलीज़ की स्थिति

इस समीक्षा में `main` का `352c613` और Draft PR का `a38bea6` जाँचा गया। मैप की फ़ोटो समीक्षा और Snapdragon 680 पर 100-बॉट तुलना पूरी होने पर मेन आर्किटेक्ट और को-पायलट रिलीज़ का फैसला करेंगे।

## मेन आर्किटेक्ट और को-पायलट की समीक्षा

| फ़ोटो या स्थान | को-पायलट का अवलोकन | बदलाव और उसकी जाँच |
| --- | --- | --- |
| Old Village केबिन, पुरानी exterior फ़ोटो | ढलवाँ छत का आकार साफ़ है। नीचे नींव की हल्की पट्टी लगातार दिखती है। छत की धारियाँ दोहराती हैं और सामने का शीशा सपाट दिखता है। | PR में फ़र्श पर दिशात्मक लकड़ी की बनावट, किनारों और संपर्क छाया पर काम है। समान कैमरे से नई exterior, wall और foundation फ़ोटो की समीक्षा जारी है। |
| Valley Settlement घर, पुरानी सीढ़ियों की फ़ोटो | सीढ़ियों की दिशा पढ़ी जाती है। नीचे का कोना गहरा है और दरवाज़े के पास दीवार पर बाहर की रोशनी का असर कम है। | PR में फ़र्श के vertex रंगों से हल्की daylight fill आज़माई गई। कुछ ऊपरी कमरों में उसका केंद्र असली पिछली खिड़की से अलग है। को-पायलट ने उसी कैमरे और खिड़की की वास्तविक जगह से अगली तुलना माँगी। |
| EasternPort गैरेज और घाट | पहले राउंड की समीक्षा में घाट का deck और उसका collider गैरेज के अंदर मिला। घाट के नए मोड़ में भी अंतिम प्लेटफ़ॉर्म की ऊपर और नीचे की दो सतहों पर 80–80 m² का coplanar overlap था। | PR ने डेक को गैरेज से दूर मोड़ा। इस सत्र के सुधार में घाट के सिरे का deck एक जुड़ी हुई सतह है। रैंप और डेक की UV एक ही world scale पर हैं। Mesh GUID और बाहरी bounds सत्यापित हैं। |
| तीन गोदामों का material राउंड | पुरानी सतहों में plaster, shutter, roof और glazing आपस में मिलते थे। PR की समीक्षा में पास से दीवार की बनावट और नींव की पट्टी आगे जाँचने के लिए दर्ज हैं। | मौजूदा opaque materials के tint, smoothness और texture tiling ट्यून किए गए। Material slots और render passes की संख्या समान है। |

Old Village और Valley की मूल पुरानी फ़ोटो [GitHub Releases](https://github.com/sundamunda299-rok/Unity-Game-Aris/releases/tag/architecture-photos-20261203) पर हैं। रिलीज़ का स्रोत `352c613` है।

## मोबाइल बजट के लिए बनावट, रोशनी और रास्ते

- PR में 83 authored घरों के लिए पाँच shared materials और आठ textures हैं। खिड़कियों और दरवाज़ों के किनारों, plaster, लकड़ी और सीढ़ी के जोड़ में उन्हीं assets से गहराई बनाई गई। Floor slab और decorative foundation की सतहों में 16 mm का अंतर रखा गया है ताकि एक ही तल की झिलमिलाहट हटे।
- Interior daylight और contact shading को geometry के vertex रंगों में रखा गया है। Native door और window openings को playability checks में शामिल किया गया है। नई रोशनी का असर समान कैमरा, exposure और render settings में जाँचना है।
- घाट के mesh में 820 से 780 vertices और 410 से 394 triangles हुए। एक opaque submesh और वही MeshCollider asset reference है। 16,384 deck-footprint samples में पहले 355 बिंदुओं पर overlap दोहराया गया। नई mesh में overlap और खुले बिंदु शून्य रहे। को-पायलट ने दोनों सतहों का footprint, winding, normals और रैंप का जोड़ अलग से जाँचा।
- छह runtime placements लौटने के बाद PR में सामान्य मैच के दौरान 16 runtime घर और पाँच towers आए। इसलिए समान authored triangle count के साथ भी target phone पर सक्रिय renderers, memory और frame time मापना ज़रूरी है।

## सत्यापन

| जाँच | साक्ष्य |
| --- | --- |
| घरों की traversal और collision | PR में Unity के 83 घर और 3,117 checks दर्ज हैं। इसमें 606 walking runs, 973 window jumps और 21,900 clearance samples शामिल हैं। |
| सामान्य Play Mode match | PR में Unity Editor पर 99 घर, पाँच runtime towers और 100 चलते प्रतिद्वंद्वी दर्ज हैं। |
| GLES3 और Vulkan shader checks | PR में 340 variants और शून्य failures तथा warnings दर्ज हैं। |
| PR के मूल फ़ोटो राउंड | 48 घरों पर 96 PNG, गोदामों के चार matched angles और घाट के दो matched angles PR में दर्ज हैं। मौजूदा Codespace में उनकी मूल फ़ाइलें नहीं मिलीं। |
| इस सत्र की स्वतंत्र source QA | घर, settlement expansion, facade और Android house shader की 32 जाँचें पास हुईं। को-पायलट की चार native district contract जाँचें भी पास हुईं। |
| इस सत्र का Unity फ़ोटो राउंड | Unity 6000.3.26f1 का license सत्यापित हुआ। अलग `/tmp` प्रोजेक्ट में सुरक्षित assets से नए native कैमरा captures चल रहे हैं। |
| Snapdragon 680 और Adreno 610 | जुड़े हुए target handset का परीक्षण उपलब्ध नहीं है। समान route, graphics API, quality, render scale और 100 bots पर baseline/candidate CPU और GPU frame times, p95/p99, peak memory, batches और warm FPS तुलना बाकी है। |

## प्रकाशन और Codespace

GitHub sign-in पूरा हुआ और उसी Codespace में Cloudflare का `pwd` सफल रहा। मुख्य Codespace में foliage ब्रांच के 29 स्थानीय बदले path मिले। Unity परीक्षण `/tmp` की अलग प्रोजेक्ट कॉपियों में किए गए। Codespace account को canonical GitHub repository में read स्तर मिला और नए PortDock Git LFS object का upload अस्वीकृत हुआ। इस सत्र की नई mesh समीक्षा वाली कॉपी में है।

पूरे मैप के matched exterior और interior captures, gameplay clearance और 100-बॉट Snapdragon तुलना के बाद final merge, Codespace sync और फ़ोटो ZIP की पुष्टि होगी।
