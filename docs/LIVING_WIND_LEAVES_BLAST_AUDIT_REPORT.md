# Aaris की हवा, गिरते पत्ते और धमाके

2 दिसंबर 2026 · Unity 6000.3.26f1 और URP · बजट लक्ष्य Snapdragon 680, Adreno 610 और 4–6 GB RAM

## दायरा

ऑडिट की शुरुआत GitHub main और Cloudflare से जुड़ी Codespace checkout के कमिट `3ece5afa80f65f14545e8c80e1b7758be1d08f08` से हुई। मौजूदा रेपो में 15 सीन, 120 प्रीफैब, 169 C# फ़ाइलें, 26 शेडर, 6 Shader Graph और 11 HLSL फ़ाइलें गिनी गईं। इनमें हवा, पत्ती, ऑडियो और रिएक्शन के runtime callers और serialized संदर्भ ट्रेस किए। 34 WAV और 15 OGG एसेट मिले। सीन और प्रीफैब में कोई serialized AudioSource या Mixer Group नहीं मिला। प्लेयर का `AarisAudioDirector` मैच में ऑडियो स्रोत बनाता है और मिक्स संभालता है।

मुख्य टेरेन से बेक हुए इंडेक्स में 1,939 पेड़, 7,756 पत्ती एंकर और 116 × 116 सेल हैं। को-पायलट ने पत्ती के एटलस का SHA-256 इंडेक्स में दर्ज हैश से मिलाया। एंकर पास की असली कैनोपी से रिलीज़ चुनते हैं। एक पेड़ के एंकर उसका साझा रिलीज़ बजट इस्तेमाल करते हैं।

## आर्किटेक्ट और को-पायलट की समीक्षा

| को-पायलट ने क्या पकड़ा | आर्किटेक्ट का निर्णय और जाँच |
| --- | --- |
| लाइव हवा का औसत बहाव सही था। पत्ती का पार्श्व झूला हमेशा विश्व के +X अक्ष से निकाला जाता था, क्योंकि उड़ान के terminal X/Z शून्य थे। | लॉन्च पर हवा की क्षैतिज दिशा स्टोर की। पत्ती का झूला उस अक्ष पर रहता है और drag के साथ लाइव हवा का बदलता बहाव उड़ान में जुड़ता है। 12 दिशाओं में 4,332 पोज़िशन जाँचीं। |
| PhysX की जाँच के लिए 25 मिमी की सुरक्षित दूरी अंतिम पत्ती में भी दिखाई देती थी। | swept path की दूरी रखी। संपर्क और पत्ती के चपटा होने के बाद शेडर सतह के मापे गए अंतर को 3 मिमी तक घटाता है। आसपास की आठ height samples नीचे बैठने की सीमा तय करती हैं। |
| कैनोपी और पत्ती की रेडियल दिशा ठीक तने के ऊपर हुए धमाके में अलग fallback अक्ष इस्तेमाल कर रही थीं। | दोनों दृश्य प्रतिक्रियाओं का fallback +Z किया। सामान्य धमाका पेड़ से बाहर की तरफ लॉन्च करता है और उसी इवेंट की उम्र से शाखा की स्थिति और वेग लेता है। |
| कई पत्तों को एक साथ नए स्वीप की जरूरत पड़ने पर कम इंडेक्स वाले कार्ड पहले बजट लेते थे। | अगली फ़्रेम में उस पत्ती से क्रम शुरू होता है जिसे पहले हवा में रहने के लिए नई जाँच चाहिए। 40 queries की अधिकतम सीमा और 32 कार्ड का पूल है। |
| combat pool भरने पर धीमी पत्ती की सरसराहट को कोई voice नहीं मिल सकती थी। दूर का विस्फोट भी world voice ले सकता था। | रिलीज़ की ध्वनि पत्तियों के मौजूदा rustle bed में मिलती है। सक्रिय listener से 76 मीटर के बाहर का grenade cue voice या world mix का बजट नहीं लेता। |
| प्लेयर की गोली का foliage hook था। बॉट का पहले hit पर रुकने वाला path पत्ती सिस्टम तक नहीं पहुँचता था। | बॉट का सीमित shot segment कैमरे के पास इस्तेमाल होता है। पहले hit पर cutoff, उसी फ़्रेम में player shot की प्राथमिकता और एक बार में अधिकतम दो बॉट-पत्ते हैं। |

## हवा और पेड़ों का बहाव

- एक साझा clock दो यात्रा करती gust fronts और कैनोपी/पत्ती का phase प्रकाशित करती है। हवा की बदलती गति पिछला phase दोबारा नहीं लिखती। CPU और HLSL एक ही world-space gust लेते हैं। ऑडियो listener पर और कैनोपी अपने root पर उसी फ़्रेम का field पढ़ते हैं।
- authored दिशा में बदलाव अधिकतम 0.45 rad/s और wind strength अधिकतम 0.85 normalized unit/s बदलती है। सामान्य हवा में धीमा उतार-चढ़ाव है। सीमित float phase और double travel integration से 30 मिनट बाद भी time magnitudes सुरक्षित रहते हैं।
- तने के निचले 15% में हवा और धमाके की bend शून्य है। ऊपर coherent bend और छोटे leaf hinge की प्रतिक्रिया होती है। निकट और दूर की LOD paths साझा phase पढ़ती हैं। छोटे flutter और shock की दृश्य दूरी अलग है। 80 ज्योमेट्री केस में arc लंबाई की अधिकतम सापेक्ष त्रुटि 0.0000091 मापी गई।
- Pause में authored strength और दिशा बदलने से प्रकाशित phase नहीं बदलता। एक सेकंड के hitch पर अधिकतम 83.3 ms का दृश्य simulation step लिया जाता है। इससे दृश्य प्रतिक्रिया थोड़ी देर पीछे रह सकती है और velocity में उछाल रुकता है। पुराने camera tag या disabled कैमरे पर leaf controller मुख्य कैमरा फिर ढूँढता है।

## ऑडियो और धमाके

| ऑडियो एसेट | अवधि | लूप के जोड़ का अंतर | एसेट में आस-पास के samples का p95 अंतर |
| --- | ---: | ---: | ---: |
| `forest_air_loop` | 5.365 s | 446 LSB | 5,976 LSB |
| `forest_rustle_loop` | 6.665 s | 7,378 LSB | 13,704 LSB |
| `wind_rush_loop` | 1.765 s | 2,477 LSB | 13,798 LSB |
| `grenade_boom` | 1.050 s | एक बार चलने वाली क्लिप | पहले 25 ms में onset मिला |

सभी चार स्रोत 22.05 kHz mono PCM WAV हैं। तीन loops का importer PCM इस्तेमाल करता है। जनरेटर 35 ms overlap लगाकर wrap पर स्रोत के आस-पास के samples जोड़ता है। जोड़ के दोनों ओर का sample अंतर बाकी waveform के p95 से कम था। हवा के bed की मात्रा, pitch, low-pass और stereo pan साझा gust और दिशा से चलते हैं। ऊँचाई के साथ gain और cutoff में हल्की वृद्धि है। पास की कैनोपी सरसराहट के सामान्य bed की दिशा तय करती है। पत्ते छूटने पर 75 ms के attack वाला 720 ms accent उसी bed में जुड़ता है और करीब 26 मीटर की सीमा में हल्का होता जाता है। Air और rustle की priority क्रमशः 88 और 96 है। World shots की सामान्य priority 180 है।

Grenade के एक gameplay इवेंट से 3D boom, foliage shader और रिलीज़ planner शुरू होते हैं। पास के boom की priority 72 और linear rolloff 4 से 76 मीटर है। 3 shock slots overlap कर सकते हैं। स्टेज 1 आने वाली visual wave के साथ radial impulse देता है। स्टेज 2 शाखा के लौटने के दौरान करीब 0.35–1.20 सेकंड में अलग-अलग एंकर से रिलीज़ शेड्यूल करता है। पेड़ की दूरी के हिसाब से visual delay बढ़ता है और strength घटती है। wave speed दृश्य प्रतिक्रिया के लिए authored है। मैप के ऑडिट किए गए gameplay callers में grenade detonation सक्रिय blast ingress था। प्लेयर की कैनोपी प्रतिक्रिया 2–4 पत्ते माँगती है। पास के बॉट शॉट के लिए 0.35 सेकंड का अलग admission interval है। बॉट detection में मौजूद hit result और बेक किए हुए एंकर इस्तेमाल होते हैं।

Android पर शुरुआती grenade और drop cues ठंडी शुरुआत में तैयार होते हैं। बाकी clips का क्रमिक load disable पर रुकता है और component लौटने पर पहले से तैयार clips छोड़कर आगे बढ़ता है। रिलीज़ accent index अनुपलब्ध होने पर भी loaded rustle clip इस्तेमाल कर सकता है।

## पत्ते का पूरा सफ़र

- बेक हुई शाखा से निकला पत्ता अपना रंग और UV कैनोपी के एटलस से लेता है। सामान्य रिलीज़ में stagger और gust threshold हैं। लॉन्च की दिशा के हिसाब से धीमा sway और yaw/tumble है। उड़ान का औसत बहाव लाइव हवा से drag के ज़रिए मिलता है। उलटी दिशा आने पर velocity क्रम से बदलती है।
- सामान्य लम्बाई करीब 12.5–16.8 सेमी है। शेडर में दोनों तरफ के लिए cutout lighting और हल्की transmission है। रंग और depth pass एक ही mask पढ़ते हैं। आँख के बहुत पास आकार और coverage घटते हैं।
- पास के TerrainCollider पर प्रमाणित पथ समतल ज़मीन और ढलान का native normal लेता है। संपर्क पर केंद्र रुकता है और पत्ता ढलान के समानांतर बैठता है। लगभग 2.30–3.60 सेकंड के कुल rest के अंतिम 0.74 सेकंड में mask और size धीरे कम होते हैं। दीवार, hole और असुरक्षित किनारे पर पत्ता अंतिम जाँचे हुए बिंदु पर fade होता है।
- पूरी 32-slot क्षमता में चालू कार्डों का जीवनकाल जारी रहता है। Combat के लिए 8 slot सुरक्षित हैं। हर फ़्रेम 2 नए flight plans और अधिकतम 40 non-alloc physics queries हैं। Terrain-height sample और बाइनरी एंकर lookup की अलग स्थिर सीमाएँ हैं। पत्तियों के GameObject, mesh, material और data arrays शुरू में pooled होते हैं। Teardown पर runtime mesh और material dispose होते हैं।

## सत्यापन

| जाँच | नतीजा |
| --- | --- |
| 30 मिनट का C# weather clock | 72,000 मिश्रित 30/60 Hz फ़्रेम। Negative, NaN, infinity, pause, 1 सेकंड hitch और scene teardown केस पास। |
| Authored wind retarget | 600 फ़्रेम में 180° दिशा बदलना, strength ramp, root lock और pause केस पास। |
| Flight math और HLSL | 400 CPU/HLSL center samples में अधिकतम अंतर 0.03 मिमी। 1,200 orientation केस। स्वतंत्र 12-बेयरिंग सिमुलेशन में 4,332 points और 0.000000046 m अधिकतम rotation त्रुटि। |
| Native Unity PhysX | 9/9 साफ पथ। दीवार और hole अस्वीकार। 22° ढलान पर 25 मिमी certified clearance और 3 मिमी settled gap। असल सीन के 32 anchors में 31 स्वीकार। एक path native contact जाँच में अस्वीकार। पूल भरा होने पर सभी 32 सक्रिय slots सुरक्षित रहे। |
| Editor shader bytecode | OpenGLCore, GLES3x और Vulkan में 6 instanced leaf pass प्रोग्राम और 108 SpeedTree variants। इन backends में Unity vertex और fragment को एक साथ लौटाता है। |
| Native बॉट कैनोपी | एक बेक किए हुए एंकर पर 100 shot callbacks में 1 spatial query और 0 detection casts। दो पत्ते आरक्षित हुए। दीवार के endpoint, same-frame player veto और duplicate burst का व्यवहार सही रहा। |
| Unity Play Mode और fixed-step probe | Native terrain पर 13.50 s के 412 updates में पहला blast leaf 0.067 s, recoil 0.767 s, पहला contact 4.367 s और उसी पत्ती का fade पूरा 6.733 s पर। 12 सक्रिय पत्ते और 6 physics queries की peak। हवा पलटने के बाद हवा के साथ drift पलटा। हवा और सरसराहट दोनों शुरू हुईं और release accent मिला। |
| ऑडियो दबाव | वास्तविक Unity voice pool में 3 overlapping boom voices, 8 world voices, 32 real और 512 virtual का project config। 100 rival-shot audio calls के बाद तीनों boom voices लगी रहीं, 76 मीटर के बाहर के धमाकों ने स्लॉट नहीं लिया। पहले 1.05 s की combat जाँच में air और बजती हुई rustle voice virtual नहीं हुईं। DSP clock आगे बढ़ी। |
| Android source regression | 8 staged audio और startup जाँच, 7 grenade density जाँच और 100-bot combat source contract पास। Android Player की runtime माप अलग से लंबित है। |

## Adreno 610 के लिए सत्यापन सीमा

GPU-instanced leaf material में 32 slot, opaque cutout और साझा forward/depth geometry है। पत्ते अपना अलग camera-depth sampling pass, Rigidbody या Particle System इस्तेमाल नहीं करते। इस बदलाव ने नया shader keyword नहीं जोड़ा। लॉन्च दिशा के लिए style buffer में 512 bytes जुड़ते हैं। हवा में हर फ़्रेम केवल carry आँकड़े बदलते हैं। इन बजटों की source और Editor जाँच हुई।

इस Linux Codespace में Snapdragon 680 / Adreno 610 का physical handset उपलब्ध नहीं था। वास्तविक 100-बॉट Android मैच के p95/p99, GPU समय, GC प्रति फ़्रेम, RAM और thermal soak माप लंबित हैं। डिवाइस पर 30 मिनट का zero-stutter या zero frame drop सत्यापित नहीं हुआ। बदले हुए runtime को Unity में C# या shader compile error के बिना जाँचा गया। प्रोजेक्ट के baseline C# warnings और Linux Editor की Search indexing exception native logs में मौजूद थे।

## जाँच दोहराने के लिए

- Unity Editor के `AarisLeafContactValidation.ValidateLivingWorld` से leaf bytecode, audio import, full pool और native terrain contacts जाँचें। [Editor fixture](../Assets/AarisWorld/Editor/AarisLeafContactValidation.cs)
- `run_leaf_motion_csharp.py` से production wind और flight math, PCM audio और CPU/HLSL parity चलाएँ। [C# और shader math runner](../Tools/Validation/run_leaf_motion_csharp.py)
- `AarisSpeedTreeVariantQA.Run` से OpenGLCore, GLES3x और Vulkan में SpeedTree के surface और LOD variants चलाएँ। [SpeedTree variant fixture](../Assets/AarisWorld/Editor/AarisSpeedTreeVariantQA.cs)

आर्किटेक्ट और को-पायलट ने असली सीन में धमाके से पहले और पहले पत्ते के समय के फ्रेम देखे। नियंत्रित टेरेन पर उड़ान और पहले contact के close-up भी बने। क्लोज़-अप में पत्ती की सीमा घास से साफ़ अलग नहीं दिखी। Tumble, contact और fade की पुष्टि orientation tests और fixed-step timeline से हुई। सामान्य गति पर लगातार पूरे सीन वाला software-rendered playback समय-सीमा में पूरा नहीं हुआ। ऑडिट के फ्रेम, लॉग और अस्थायी test fixture `/tmp` में रखे गए।
