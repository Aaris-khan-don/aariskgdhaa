# Aaris: combat, HP, loot और gunplay सुधार की रिपोर्ट

**जाँच की तारीख:** 1 दिसंबर 2026 (IST)

**सत्यापित repository:** [sundamunda299-rok/Unity-Game-Aris](https://github.com/sundamunda299-rok/Unity-Game-Aris)

**काम शुरू करते समय main:** `d80fc640e49aaf34589a7b37fe9db8a230624896`

## 1. क्या हासिल हुआ

इस बदलाव ने गोली लगने से लेकर HP घटने, kill-credit, बॉट की मौत, loot और healing तक कई वास्तविक कमजोरियाँ ठीक की हैं। साथ में वास्तविक गोली के रास्ते पर पास से गुजरने की आवाज़ और खोखे के जमीन छूने पर सही समय की clink जोड़ी गई है। मौजूदा gun models, recoil/scope profiles, bounded VFX pools और death-crate व्यवस्था को पढ़कर उन्हीं में सुधार किया गया।

PUBG Mobile/Free Fire MAX जैसी गुणवत्ता हमारा लक्ष्य है। इस रिपोर्ट में उनसे श्रेष्ठ होने, 0 ms lag, पूरे गेम में zero-GC या Snapdragon पर locked FPS का दावा नहीं किया गया है। यहाँ नीचे लिखे native परिणाम वास्तविक Unity Editor के हैं; Android handset measurement अलग काम है।

## 2. पहुँच, audit और काम की सीमा

Cloudflare के वर्तमान authenticated management connection से चुने हुए Codespace में command चलाकर उसका वास्तविक stdout और exit code जाँचा गया। `pwd` ने `/workspaces/Unity-Game-Aris` लौटाया; यह केवल public health endpoint की जाँच नहीं थी। उसी मशीन का स्थापित Unity **6000.3.26f1** इस्तेमाल हुआ।

शुरुआती snapshot की inventory में **157 Assets C# scripts**, **65 सीधे AarisWorld gameplay scripts और 2 nested third-party helpers**, **120 prefabs**, तथा **15 scenes** थे। Tools में रखे C# validation programs जोड़ने पर repository में कुल 172 tracked C# files थे। नए तीन Editor QA fixtures इसके अतिरिक्त हैं।

गहरी समीक्षा में player firing/reload/switch, weapon catalogue, damage receivers, hit-feedback, armor, bot physical/virtual combat, visibility और cover, medkit channel, ground pickup, death-crate inventory transfer, physics overflow handling और audio/VFX lifetime शामिल रहे। prefab/scene inventory और resource wiring भी देखी गई। यह हर authored scene/prefab का अलग visual render अथवा पूरी दुनिया की कला-गुणवत्ता certification नहीं है।

| क्षेत्र | वर्तमान code में क्या मिला | किया गया काम |
| --- | --- | --- |
| Guns | SMG, AssaultRifle, BattleRifle, Sniper, Shotgun, DMR, Pistol; अलग profiles और models | सातों के native body/head damage और firing paths जाँचे; callback के बाद गलत outgoing damage ठीक किया |
| Health/armor | HP, helmet और death events पहले से थे | प्रत्येक hit का स्वीकार किया गया नुकसान और असली lethal attacker स्थिर किया |
| Bots | bounded near combat, logical distant simulation, दो player-attack slots, cover/range checks | एकमात्र death bookkeeping; physical ray का origin audio में सीधे reuse |
| Loot crate | वास्तविक बची बंदूक/ammo/medkits, 100 logical records, अधिकतम 16 visible pooled crates | मौजूदा व्यवस्था बचाई; duplicate death/credit/loot का रास्ता रोका और native transfer जाँचा |
| Medical pickup | दूरी/PhysX wall check था | stance और streamed-out cover को transfer के उसी gate में जोड़ा |
| Grenade | exposure ray और एक victim पर strongest exposed hit था | streamed और pending-activation walls की सुरक्षा जोड़ी |
| Sensory | pooled streak, muzzle flame/light और mathematical casings थे | near-pass cue तथा first-contact clink; नई per-shot objects प्रणाली नहीं बनाई |

## 3. HP, damage, death और kill-credit

### एक hit की HP घटने की मात्रा callbacks से नहीं बदलनी चाहिए

पुराना health code callbacks चलने के बाद बदल चुकी HP से नुकसान समझ सकता था। कोई synchronous observer उसी समय दूसरी गोली का damage दे या healing करे तो पहले hit का नुकसान बढ़ सकता था, मिट सकता था या बाहरी nonfatal call दोबारा death publish कर सकता था। यह event-order robustness का वास्तविक दोष है; यह दावा नहीं कि सामान्य HUD हर frame ऐसा करता था।

अब `AarisOfflineHealth` callback से पहले उस call का `appliedLoss`, lethal transition और `KillingAttacker` रखता है। पुरानी public `void ApplyHitDamage(...)` API बनी है; gun feedback के लिए internal `ApplyHitDamageAndGetLoss(...)` उसी hit का स्थिर परिणाम देती है। केवल वास्तविक HP loss से `DamageRevision` बढ़ती है।

Native उदाहरण में 200 HP वाले victim पर बाहरी 10 damage के callback से 195 का nested hit आया। सही परिणाम **10 + 190 = 200 वास्तविक loss**, nested attacker को एक kill, एक death event और एक loot record रहा। Healing callback HP वापस भर दे तब भी स्वीकार की गई गोली का marker गायब नहीं होता। मृत्यु terminal रहती है; मृत actor पर नया damage/healing kill को बदल या revive नहीं कर सकता।

### बॉट की मृत्यु एक बार संभलती है

Kill-credit `Damaged` से हटकर guarded `OnDied` में गया है। `deathHandled` और health का fatal attacker सुनिश्चित करते हैं कि repeated notification से kill count, alive count या loot दोबारा न बने। इससे bot की वास्तविक बची magazine/reserve/medkits ही crate में जाती हैं। Health QA में वास्तविक production subscription और native gunplay QA में death-to-loot chain इस्तेमाल हुई है।

प्रमुख code: [Health](../Assets/AarisWorld/Scripts/AarisOfflineHealth.cs), [Equipped gun](../Assets/AarisWorld/Scripts/AarisEquippedGun.cs), [BR director](../Assets/AarisWorld/Scripts/AarisOfflineBRDirector.cs)।

## 4. Medkit और लूट की विश्वसनीयता

### Healing के बीच लगी गोली अब छिप नहीं सकती

पहले medkit cancellation मुख्यतः channel शुरू होने की HP से कम हुई HP देखता था। उदाहरण: 100 HP पर इलाज शुरू, बीच में healing से HP बढ़ी, फिर गोली लगने के बाद भी HP 100 से अधिक रही—तो वास्तविक damage के बावजूद channel बच सकता था। अब start पर damage revision ली जाती है; कोई भी वास्तविक नया HP loss channel रोक देता है। मौजूदा movement/fire/death gates भी बने हैं। Cancel होने पर kit खर्च नहीं होती; uninterrupted completion एक ही kit खर्च करके authored healing देती है। Capacity और repeated crate grants भी जाँचे गए हैं।

### नीचे बैठे पात्र को दीवार के ऊपर से medical loot नहीं मिलनी चाहिए

Medical pickup का स्थिर `.95m` ray origin crouch/prone के लिए गलत था। अब collision capsule की वर्तमान height/foot offset से pickup origin बनता है, जैसे मौजूदा gun/crate pickup में है। उसी query में cached authored cover देखा जाता है, भले streaming ने उस wall का PhysX collider अभी बंद कर रखा हो।

यही gate nearby cue और वास्तविक inventory transfer में है। Native जाँच में standing/crouch/prone, active wall, streamed wall, दोबारा active wall और wall हटने के बाद एक grant जाँचा गया। Block होने पर न medkit मिलती है, न ground record consumed होता है।

प्रमुख code: [Tactical HUD](../Assets/AarisWorld/Scripts/AarisOfflineTacticalHUD.cs), [health/medical native QA](../Assets/AarisWorld/Editor/AarisCombatHealthConsistencyQA.cs)।

## 5. ग्रेनेड और streamed cover

दूर की geometry के colliders बंद करके CPU बचाना ठीक है; उससे grenade damage दीवार पार नहीं जाना चाहिए। पुरानी blast LOS जाँच केवल वर्तमान PhysX colliders देखती थी। अब grenade launch पर मौजूद cover index एक बार cache होता है और प्रत्येक exposure ray उसी geometry से भी गुजरती है। Thrower fuse खत्म होने से पहले नष्ट हो जाए, तब भी cached cover बना रहता है; detonation के बाद reference साफ हो जाता है।

नई exact query pending nearby activation को भी देख सकती है। सामान्य gun rays का मौजूदा तेज shortcut बना है; कम-frequency blast/medical queries जरूरत पड़ने पर उसे छोड़ती हैं। DefaultRaycastLayers का नियम cached cover पर भी लगाया गया है, इसलिए Ignore Raycast layer केवल streaming के कारण अचानक ठोस नहीं बनती। Trigger, authored-disabled और हटाए गए objects phantom cover नहीं बनते।

Native test में 55m से बाहर बंद collider, nearby activation की प्रतीक्षा वाला collider, streamer disable पर वास्तविक collider restoration, thrower destruction, और एक health receiver के blocked/visible limbs जाँचे गए। Strongest exposed limb का damage एक बार लगता है; blocked limb के कारण पूरा victim अमर नहीं होता। Virtual shot के active/streamed ordinary/Ignore-Ray-cast layer paths भी जाँचे गए।

प्रमुख code: [Frag grenade](../Assets/AarisWorld/Scripts/AarisOfflineFragGrenade.cs), [nearby colliders](../Assets/AarisWorld/Scripts/AarisNearbyColliders.cs), [native cover QA](../Assets/AarisWorld/Editor/AarisFragCoverConsistencyQA.cs)।

## 6. गोली का एहसास: near-pass और खोखे की clink

### वास्तविक shot segment पर threat cue

बॉट के स्वीकार किए गए physical shot का **वही ray origin और वास्तविक first-hit endpoint** audio को मिलता है। `TryGetSightHitAndOrigin` origin लौटाता है; अतिरिक्त native Transform reads करके उसे दोबारा नहीं बनाया जाता। पुराना unique two-argument sight helper compatibility/reflection के लिए बना है। Cosmetic VFX की दूरी/camera culling से पहले cue का निर्णय होता है। दूर के abstract bot combat के लिए काल्पनिक audible bullets नहीं बनाई गईं।

खतरा खिलाड़ी के live capsule के ऊपरी हिस्से से मापा जाता है और आवाज़ segment के वास्तविक nearest point पर बजती है। Third-person camera तक गोली को खींचा नहीं जाता। खुद की गोली, pause, nonfinite/zero-length path, listener तक न पहुँचा endpoint, उल्टी दिशा और बहुत नजदीकी muzzle यात्रा reject होती हैं। न्यूनतम शुरुआती उड़ान 3m, पास होने की radius 2.2m और सभी bots के लिए shared cooldown 90ms है।

मौलिक cue startup पर एक बार synthesize होता है: **22,050 Hz, mono, 1,984 samples, लगभग 90ms**। इसकी deterministic noise gameplay RNG नहीं बदलती। मौजूदा 8 world voices में खाली voice मिलने पर ही यह बजता है; चलते gunshot/explosion को नहीं काटता। यह recorded firearm audio या Mach-cone/acoustic propagation simulation नहीं है।

### खोखा जमीन छुए, तभी clink

पुराना muzzle-based fixed timer असली casing के ground contact से अलग था। अब player और rival के प्रत्येक casing slot में first-contact state है। पहले से मौजूद ground probe ने असली support पाया हो तो mathematical bounce के पहले contact पर उसी world position से हल्की clink बजती है। अगले bounces silent रहते हैं; slot reuse पर state reset होती है। Support न मिलने पर अनुमानित fallback plane आवाज़ नहीं बनाता।

नई Rigidbody/Collider या हर-frame raycast नहीं जोड़ी गई। मौजूदा player के 3 tracer/10 casing slots और rival के 6 muzzle-tracer/12 casing slots बने हैं। Muzzle flame, low-FPS tracer visibility, recoil/ADS profiles और actual hit endpoint के existing paths को native tests से जाँचा गया।

प्रमुख code: [Audio director](../Assets/AarisWorld/Scripts/AarisAudioDirector.cs), [player gun](../Assets/AarisWorld/Scripts/AarisEquippedGun.cs), [rival VFX](../Assets/AarisWorld/Scripts/AarisRivalGunfireVfx.cs), [sensory native QA](../Assets/AarisWorld/Editor/AarisSensoryCombatQA.cs)।

## 7. CI से मिला असली animation-import दोष

PR की पहली GitHub जाँच में `test_cc0_motion_provenance_and_guid_pairs` ने पाँच moving clips के `hasTranslationDoF` पर failure दिया। वही test, importer और metadata शुरुआती main पर भी असंगत थे। इस assertion को हटाकर CI हरा करने के बजाय वास्तविक Unity import जाँचा गया।

`AarisCharacterImport` walk, run, sprint, crouch_walk और crawl के लिए translation DoF चालू करना चाहता था, लेकिन उससे पहले हर बार saved rest skeleton खाली कर देता था। Native callback में flag true हुआ, फिर Unity के automatic avatar setup के बाद importer, source Avatar और saved metadata तीनों में false हो गया। केवल `.meta` का flag बदलने और `SaveAndReimport` करने से भी समस्या वापस आई। एक नियंत्रित A/B परीक्षण में वही populated rest skeleton बचाने पर flag सही रहा।

अब पाँच moving clips का tracked rest skeleton बचता है। Static crouch/prone/punch की पुरानी reset policy बनी है। चार KayKit clips में पहले से code में निर्धारित chest और hand mapping भी वास्तव में लागू होती है; पुरानी import warnings साफ हुईं। Sprint के पहले native output की समीक्षा में 30 authored finger mappings हटती मिलीं। इसे स्वीकार नहीं किया गया: sprint importer explicit body map को प्राथमिकता देते हुए केवल valid, nonconflicting और उसी rest skeleton में मौजूद optional mappings बचाता है। इससे source fingers के पुराने bone names और limits बने रहते हैं। यह Editor के import समय का काम है; gameplay update loop में नया mapping pass नहीं है।

पाँचों GUID, source FBX bytes और rest transforms सुरक्षित रखे गए। Hero/rival के target Avatars तथा उनके translation DoF flags नहीं बदले गए। Permanent regression gates exact पाँच-clip policy, populated saved skeleton, static controls और sprint के सभी 30 finger mappings जाँचते हैं। पुराने unconditional-clear code और fingers खोने वाले पहले native output पर संबंधित नए gates fail भी हुए।

प्रमुख code: [Character importer](../Assets/AarisWorld/Editor/AarisCharacterImport.cs), [asset regression checks](../Tools/Validation/test_offline_drop_assets.py)। Translation DoF की import consistency ठीक होना अपने-आप visible animation superiority या free runtime performance का प्रमाण नहीं है; Unity इसे एक अतिरिक्त retargeting step मानता है।

## 8. मेन एजेंट और स्वतंत्र आलोचक की वास्तविक बहस

| प्रस्ताव/सवाल | आलोचक की आपत्ति | अंतिम निर्णय |
| --- | --- | --- |
| सारे VFX/crates फिर से बनाए जाएँ? | मौजूदा bounded pools पहले से उपयोगी हैं; duplication से memory और wiring जोखिम बढ़ेगा | पुराने pools में targeted fixes और cues |
| NonAlloc buffer भरने पर बाकी hits छोड़ दें? | परिणाम unordered होते हैं; nearest wall छूट सकती है | मौजूदा retained growth और rare correctness fallback बचाए |
| Near-miss camera से मापें? | Third-person camera पात्र के पीछे है | live capsule पर खतरा, वास्तविक segment पर sound position |
| Fixed shell timer पर्याप्त है? | खोखे की गति, floor और आवाज़ का मेल नहीं | supported first contact, फिर deduplication |
| Hit feedback के लिए बाद की HP घटा लें? | synchronous healing/nested damage attribution बिगाड़ते हैं | per-call accepted loss और fatal attacker snapshot |
| Shot origin फिर से बना लें? | वही native pose दो बार पढ़ना अनावश्यक है | physics helper का origin सीधे reuse; पुराने read budgets कायम |
| टेस्ट fail हुआ तो gameplay बदल दें? | पुराना crate test optimized single mesh को गलत कह रहा था | factory पढ़कर resource identity/shared material/no-collider test मजबूत किया |
| पूरे गेम को zero-GC और locked FPS घोषित करें? | cold pools, overflow fallback, rendering/thermals अलग हैं | केवल वास्तव में मापा गया परिणाम प्रकाशित किया |
| Animation metadata में केवल flag बदल दें? | Unity अगले import में उसे फिर बंद कर रहा था | native A/B से skeleton reset का कारण पकड़कर importer ठीक किया |
| Native exporter का पूरा sprint output सीधे ले लें? | बड़े bones के tests पास होने के बावजूद 30 finger mappings खो रही थीं | authored optional mappings बचाईं और source/target finger checks जोड़े |

समीक्षा में एक नए medical fixture का disabled index और बाद में divider की वास्तविक thickness से standing-ray intersection भी पकड़ा गया। Fixture ठीक करने के बाद native behavior दोबारा चला। इन असफल प्रयासों को gameplay सफलता की तरह नहीं गिना गया।

## 9. वास्तविक verification

### Unity परीक्षण का सही दायरा

मूल checkout सुरक्षित रखते हुए `/tmp` में साधारण isolated project copy बनाई गई; **git worktree नहीं बनाया गया**। इसमें सभी Assets C# source, project settings, वास्तविक Resources और AarisWorld assets थे। अतिरिक्त terrain art का पूरा बड़ा package इसमें नहीं कॉपी किया गया। केवल इस temporary manifest से unused `com.unity.visualeffectgraph` हटाया गया; code में उसका namespace/type dependency नहीं मिला। मूल repository का manifest बदला नहीं गया। यह सीमा native compile और fixture results की व्याख्या में जरूरी है।

असली Unity Editor ने baseline और अंतिम candidate source compile किया; execute-method sentinel आया, process exit **0** और compiler `error CS...` matches **0** रहे। तीन नए QA fixtures सहित Assets C# compile हुए। Editor को एक समय में एक ही instance के साथ चलाया गया। Native test results नीचे हैं:

| Native gate | मोड | परिणाम |
| --- | --- | --- |
| Final source compile | Unity batch Editor | PASS; sentinel, exit 0, zero C# errors |
| `AarisCombatHealthConsistencyQA.Run` | Play Mode | PASS, 26 assertions |
| `AarisSensoryCombatQA.Run` | Play Mode | PASS, 30 assertions |
| `AarisFragCoverConsistencyQA.Run` | Play Mode | PASS, 28 assertions |
| `AarisProGunplayQA.Run` | Play Mode | PASS, 99 assertions |
| `AarisBotCombatIntegrationQA.Run` | Native PhysX Editor fixture | PASS, 115 assertions; 100 logical rivals |
| `AarisCombatPauseDeathQA.Run` | Native Editor fixture | PASS; pause/resume, live hit reaction और fatal cover-query skip |
| Temporary locomotion/retarget gate | Native Animator + manual PlayableGraph | PASS, 126 assertions; पाँच clips × दो target models, 330 poses |

अंतिम animation gate ने पाँचों moving source FBXs को दो-दो बार force-import किया और दूसरे import के बाद metadata byte-for-byte स्थिर पाया। Source importer और Avatar में translation DoF true, जबकि crouch/prone/punch तथा दोनों target Avatars में false रहा। Actual TacticalSoldier/authored HeroAvatar और RealisticSoldier/imported Avatar पर प्रत्येक cycle में 15 major bones और 30 finger bones जाँचे गए। सभी sampled poses finite/bounded थे, feet वास्तव में चले और production के `applyRootMotion=false` के साथ model/Animator roots का displacement तथा rotation शून्य रहे। Source FBXs, static controls और target model/Avatar files के before/after hashes समान थे। यह binding/pose integrity का परीक्षण है; foot sliding या handset retargeting cost का measurement नहीं। यह अतिरिक्त fixture केवल `/tmp` में रहा; repository में जोड़े गए नए fixtures की संख्या तीन ही है।

इस जाँच का पहला fixture exact clip-name और explicit take settings मान रहा था, जबकि production valid default `Scene` take चुनता है। वास्तविक runtime selection पढ़कर fixture ठीक हुआ। बाद का अलग compile process Linux domain-socket की 108-character path सीमा पर रुका; temporary run path छोटा करके final compile sentinel, exit 0 और zero C# errors फिर सत्यापित हुए। इन पहले असफल प्रयासों को passing checks में नहीं गिना गया।

Sensory test में **10,000 warmed finite-segment geometry calls पर 0 managed bytes** मापे गए। यह केवल उस छोटे helper का माप है। Actual native AudioSource saturation, 100 same-frame callbacks की cooldown, stance point, deterministic clip, reused casings और healing callback के बाद hit marker भी पास हुए।

### Python/source और inventory gates

**96 modules, 471 cases: 470 PASS, 1 SKIP, 0 failures, 0 errors।** Skip स्थानीय Mono compiler उपलब्ध न होने के कारण pickup-rebinding C# harness का था; इसे passing test नहीं गिना गया। इन चार standalone gates ने भी exit 0 दिया:

- `check_battle_hardening.py`
- `check_single_weapon_transactions.py` — 10,000 randomized two-slot pickup/holster/swap/fist/drop/reload transitions, ammo conservation और wall-safe pickup
- `check_weapon_loot.py`
- `check_remote_bot_combat_contract.py`

इसके अतिरिक्त अंतिम importer/metadata candidate पर Codespace की वास्तविक FBX files के साथ `python3 -m unittest Tools.Validation.test_offline_drop_assets -v` चला: **47/47 PASS**। इसमें मूल provenance/translation-DoF check तथा दो नए skeleton/finger regression checks शामिल हैं। यह module ऊपर के 96-module समूह में शामिल नहीं था।

पहले व्यापक run में पाँच पुरानी source assertions baseline पर भी fail हुईं। उन्हें उसी base commit के contents पर reproduce किया गया। फिर वर्तमान code के वास्तविक invariants के अनुसार सुधारा: retaliation का 1.5s helper clock, bounded 32-segment terrain sampling, cached terrain accessor, post-movement dormant pose ordering और actual travel से 1.4 animation blend। Guard हटाए नहीं गए; long ridge/boundary और ordering coverage बढ़ाई गई। नया अतिरिक्त Transform-read regression भी इसी प्रक्रिया में मिला और runtime में ठीक हुआ।

### पुनः चलाना

नए native fixtures repository में हैं। Dedicated temporary Unity project पर installed Editor को `-batchmode -projectPath <temporary-project> -executeMethod Aaris.MapReview.Editor.<Fixture>.Run -logFile <temporary-log>` दें। Play Mode fixtures के साथ `-quit` न दें; वे स्वयं Play Mode चलाकर परिणाम लिखते हैं और सही exit code लौटाते हैं। Linux headless machine में उचित display/Xvfb आवश्यक है। Native reports `Path.GetTempPath()` के संबंधित `aaris-...-qa/report.txt` में लिखी जाती हैं। किसी खुले/dirty user Editor project पर ये fixtures न चलाएँ।

## 10. Git सुरक्षा और delivery

केवल इस काम की reviewed source, QA, संबंधित validation contracts और यह रिपोर्ट commit की गई। नई branch/PR के लिए existing checkout का उपयोग हुआ; कोई नया git worktree, blanket staging, hard reset, checkout-all, force-push या दूसरे agent की edits overwrite नहीं की गईं। Temporary transfer और Unity test artifacts `/tmp` में रहे। बदलने से पहले expected file hashes तथा apply dry-run, और commit से पहले explicit staged-file list जाँची गई।

Unity से निकले चार खाली `animationImportWarnings` fields के अंत से केवल एक-एक trailing space हटाई गई, ताकि Git whitespace check साफ रहे। Parsed YAML से native output के साथ समानता जाँची गई; GUID, rig, limits या import policy में इससे कोई बदलाव नहीं है।

यह रिपोर्ट और code [PR #57](https://github.com/sundamunda299-rok/Unity-Game-Aris/pull/57) की एक ही reviewed delivery में हैं। उसके Checks और merge record तथा [रिपोर्ट का main commit history](https://github.com/sundamunda299-rok/Unity-Game-Aris/commits/main/docs/COMBAT_GUNPLAY_UPGRADE_REPORT.md) स्थायी delivery records हैं। Codespace sync के लिए clean-tree/hash guards और canonical main तक सुरक्षित fast-forward का ही रास्ता रखा गया; अनपेक्षित concurrent edits overwrite नहीं की जातीं।

## 11. प्रदर्शन और अगले प्रमाण की साफ सीमा

इस बदलाव का उद्देश्य hot path हल्का और combat सही रखना है। Near-pass में नया per-shot clip/source/coroutine नहीं; casing clink existing probe/bounce पर है; grenade cover lookup प्रति launch cache है; loot के 100 logical records/16 visible objects बने हैं। फिर भी initial/lazy pool construction और extreme dense-query fallback allocations मौजूद हैं। इन्हें छिपाकर पूरे गेम को zero-GC कहना गलत होगा।

अभी प्रमाणित नहीं हैं: Snapdragon 680/Adreno 610 के sustained FPS और frame-time percentiles, temperature/battery, पूरे Android APK का build/install, headphone पर अंतिम sound tuning, हर level की visual quality, networked multiplayer fairness या पूर्ण projectile/Mach-wave physics। Casing का floor एक बार sampled plane है, इसलिए stairs/ledges की पूर्ण dynamic collision simulation नहीं है। अगले handset session में cold spawn, sustained automatic fire, 100 logical bots, loot-heavy area, frame-time/GC और thermal measurements ही quality comparison का आधार बनने चाहिए।

### तकनीकी स्रोत

- [Unity 6000.3 — Physics.RaycastNonAlloc](https://docs.unity.com/en-us/engine/6000.3/script-reference/unityengine/physics/raycastnonalloc): full buffer nearest hits की guarantee नहीं देता; इसलिए overflow correctness बचाई गई।
- [Unity — Garbage collection best practices](https://docs.unity.cn/Manual/performance-garbage-collection-best-practices.html): reusable pools और collection reuse allocations घटाने के आधार हैं; स्वयं device performance का प्रमाण नहीं।
- [Unity 6000.3 — Muscle and settings](https://docs.unity.com/en-us/engine/6000.3/manual/animation-section/animation-mecanim/avatar-creationand-setup/muscle-definitions): translation DoF चुनिंदा bone translations को retarget करने देता है और उसका अतिरिक्त काम होता है।
- [Unity reference source — AvatarSetupTool](https://github.com/Unity-Technologies/UnityCsReference/blob/master/Editor/Mono/Inspector/Avatar/AvatarSetupTool.cs): automatic skeleton setup की जाँच का शुरुआती संकेत; installed Unity के ऊपर वर्णित A/B परिणाम वास्तविक version-specific प्रमाण हैं।
- ऊपर दिए repository source/QA links इसी implementation और दोहराए जा सकने वाले behavior checks के प्राथमिक संदर्भ हैं।
