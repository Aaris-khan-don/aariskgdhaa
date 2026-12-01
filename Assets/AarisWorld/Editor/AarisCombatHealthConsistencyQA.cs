#if UNITY_EDITOR
using System;
using System.Collections;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Aaris.MapReview.Editor
{
    // Executes the real health callbacks, rival death chain and medkit channel
    // in one temporary Play Mode scene. No native project scene is saved.
    [InitializeOnLoad]
    public static class AarisCombatHealthConsistencyQA
    {
        private const string Session = "AarisCombatHealthConsistencyQA";
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        private static readonly string Output = Path.Combine(Path.GetTempPath(), "aaris-combat-health-qa");
        private static StringBuilder report;
        private static bool runtimeError;

        static AarisCombatHealthConsistencyQA() { EditorApplication.update += Tick; }

        public static void Run()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("DEDICATED_BATCH_EDITOR_REQUIRED");
            Directory.CreateDirectory(Output);
            SessionState.SetBool(Session + "Start", true);
            SessionState.SetBool(Session + "Active", false);
            SessionState.SetBool(Session + "Tested", false);
            SessionState.SetBool(Session + "Finish", false);
            SessionState.SetInt(Session + "Exit", 1);
        }

        private static void Tick()
        {
            if (SessionState.GetBool(Session + "Finish", false))
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode) return;
                SessionState.SetBool(Session + "Finish", false);
                SessionState.SetBool(Session + "Active", false);
                EditorApplication.Exit(SessionState.GetInt(Session + "Exit", 1));
                return;
            }
            if (SessionState.GetBool(Session + "Start", false))
            {
                if (EditorApplication.isCompiling || EditorApplication.isUpdating ||
                    EditorApplication.isPlayingOrWillChangePlaymode) return;
                SessionState.SetBool(Session + "Start", false);
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                SessionState.SetBool(Session + "Active", true);
                EditorApplication.isPlaying = true;
                return;
            }
            if (!SessionState.GetBool(Session + "Active", false) || !EditorApplication.isPlaying ||
                Time.frameCount < 3 || SessionState.GetBool(Session + "Tested", false)) return;
            SessionState.SetBool(Session + "Tested", true);
            Test();
        }

        private static void Set(object target, string name, object value) =>
            target.GetType().GetField(name, Private).SetValue(target, value);
        private static T Read<T>(object target, string name) =>
            (T)target.GetType().GetField(name, Private).GetValue(target);
        private static object Call(object target, string name, params object[] args) =>
            target.GetType().GetMethod(name, Private).Invoke(target, args);
        private static GameObject Child(Transform root, string name)
        {
            var actor = new GameObject(name);
            actor.transform.SetParent(root, false);
            return actor;
        }
        private static AarisOfflineHealth Health(GameObject actor, float hp = 200f)
        {
            var health = actor.AddComponent<AarisOfflineHealth>();
            Set(health, "current", hp);
            return health;
        }
        private static float Hit(AarisOfflineHealth target, float amount, GameObject attacker,
            bool headshot = false) =>
            (float)Call(target, "ApplyHitDamageAndGetLoss", amount, attacker, headshot);
        private static void Check(bool pass, string label)
        {
            if (!pass) throw new InvalidOperationException(label);
            report.AppendLine("PASS " + label);
        }
        private static void Log(string message, string stack, LogType type)
        {
            if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
                runtimeError = true;
        }

        private static void Test()
        {
            report = new StringBuilder("UNITY=" + Application.unityVersion + "\nPLAY_MODE=true\n");
            runtimeError = false;
            Application.logMessageReceived += Log;
            var root = new GameObject("Temporary health consistency QA");
            float savedScale = Time.timeScale;
            int exit = 1;
            try
            {
                Time.timeScale = 1f;
                CheckNestedFatality(root.transform);
                CheckHealthAndArmor(root.transform);
                CheckMedkit(root.transform);
                Check(!runtimeError, "No Unity error or exception in runtime fixtures");
                report.AppendLine("RESULT=PASS");
                exit = 0;
            }
            catch (Exception error)
            {
                report.AppendLine("RESULT=FAIL\n" + error.GetBaseException());
            }
            finally
            {
                Object.DestroyImmediate(root);
                Time.timeScale = savedScale;
                Application.logMessageReceived -= Log;
                File.WriteAllText(Path.Combine(Output, "report.txt"), report.ToString());
                SessionState.SetInt(Session + "Exit", exit);
                SessionState.SetBool(Session + "Finish", true);
                EditorApplication.isPlaying = false;
            }
        }

        private static void CheckNestedFatality(Transform root)
        {
            var firstAttacker = Child(root, "Outer nonfatal attacker");
            var killer = Child(root, "Nested lethal attacker");
            var director = Child(root, "Director").AddComponent<AarisOfflineBRDirector>();
            director.enabled = false;
            Set(director, "player", killer.transform);
            Set(director, "activeRivals", 2);
            var crate = director.gameObject.AddComponent<AarisDeathCrateWorld>();
            Set(director, "deathCrates", crate);
            var actor = Child(root, "Reentrant victim");
            var health = Health(actor);
            Type rivalType = typeof(AarisOfflineBRDirector).Assembly.GetType(
                "Aaris.MapReview.AarisOfflineRival", true);
            Component rival = actor.AddComponent(rivalType);
            Set(rival, "owner", director);
            Set(rival, "health", health);
            Set(rival, "spatialSlot", 0);
            Set(rival, "carriedGun", AarisWeaponCatalog.Get("DMR"));
            Set(rival, "carriedMagazine", 3);
            Set(rival, "carriedReserve", 17);
            Set(rival, "medkits", 0);
            health.Died += (Action<AarisOfflineHealth>)Delegate.CreateDelegate(
                typeof(Action<AarisOfflineHealth>), rival, rivalType.GetMethod("OnDied", Private));
            health.Damaged += (Action<AarisOfflineHealth, float, GameObject>)Delegate.CreateDelegate(
                typeof(Action<AarisOfflineHealth, float, GameObject>), rival,
                rivalType.GetMethod("OnDamaged", Private));
            bool entered = false, fatalHealthWasDead = false;
            int deaths = 0, hits = 0;
            float totalLoss = 0f, innerLoss = 0f;
            health.HealthChanged += changed =>
            {
                if (changed.CurrentHealth == 0f) fatalHealthWasDead = changed.IsDead;
                if (entered) return;
                entered = true;
                innerLoss = Hit(changed, 195f, killer);
            };
            health.Damaged += (changed, loss, attacker) => { hits++; totalLoss += loss; };
            health.Died += changed => deaths++;

            float outerLoss = Hit(health, 10f, firstAttacker);
            Check(Mathf.Approximately(outerLoss, 10f) && Mathf.Approximately(innerLoss, 190f) &&
                Mathf.Approximately(totalLoss, 200f) && hits == 2,
                "Nested hits each return and publish only their own accepted HP loss");
            Check(deaths == 1 && health.IsDead && health.CurrentHealth == 0f && fatalHealthWasDead &&
                health.KillingAttacker == killer && health.DamageRevision == 2u,
                "One terminal death preserves the actual nested lethal attacker");
            var records = Read<IList>(crate, "drops");
            Check(Read<int>(director, "playerEliminations") == 1 &&
                Read<int>(director, "activeRivals") == 1 && records.Count == 1,
                "Production Died subscription credits one kill and one loot crate");
            object record = records[0];
            var gun = Read<AarisWeaponState>(record, "gun");
            Check(gun != null && gun.Spec.id == "DMR" && gun.Magazine == 3 &&
                Read<int>(record, "looseAmmo") == 17 && Read<int>(record, "medkits") == 0,
                "Nested fatality preserves the bot's actual unspent inventory");
            Call(rival, "OnDied", health);
            Check(records.Count == 1 && Read<int>(director, "playerEliminations") == 1 &&
                Read<int>(director, "activeRivals") == 1,
                "Repeated death notification cannot duplicate loot, kill credit or alive decrement");
            health.RestoreHealth(200f);
            Check(Hit(health, 250f, firstAttacker) == 0f && deaths == 1 &&
                health.CurrentHealth == 0f && health.KillingAttacker == killer,
                "Post-death damage and healing cannot revive or reattribute the victim");
        }

        private static void CheckHealthAndArmor(Transform root)
        {
            var health = Health(Child(root, "Healing observer victim"), 100f);
            bool restored = false;
            float damageEventLoss = 0f;
            health.HealthChanged += changed =>
            {
                if (restored) return;
                restored = true;
                changed.RestoreHealth(10f);
            };
            health.Damaged += (changed, loss, attacker) => damageEventLoss += loss;
            Check(Hit(health, 10f, null) == 10f && health.CurrentHealth == 100f &&
                damageEventLoss == 10f && health.DamageRevision == 1u,
                "Healing inside HealthChanged cannot erase a real damage notification");
            uint revision = health.DamageRevision;
            Check(Hit(health, float.NaN, null) == 0f && Hit(health, float.PositiveInfinity, null) == 0f &&
                Hit(health, -10f, null) == 0f && Hit(health, 0f, null) == 0f &&
                health.DamageRevision == revision && health.CurrentHealth == 100f,
                "Rejected damage does not change health, feedback or interruption revision");
            var armor = Health(Child(root, "Helmet victim"));
            Check(armor.TryEquipHelmet(), "Helmet equip starts with available durability");
            float bodyLoss = Hit(armor, 20f, null);
            float beforeHelmet = armor.HelmetDurability;
            float headLoss = Hit(armor, 20f, null, true);
            Check(bodyLoss == 20f && beforeHelmet == 75f && Mathf.Approximately(headLoss, 13f) &&
                Mathf.Approximately(armor.HelmetDurability, 68f),
                "Body hits preserve helmet and head hits return armor-reduced HP loss");
        }

        private static void CheckMedkit(Transform root)
        {
            var camera = Child(root, "Temporary medical camera");
            camera.tag = "MainCamera";
            var medicalCamera = camera.AddComponent<Camera>();
            var actor = Child(root, "Medical channel actor");
            var motor = actor.AddComponent<AarisThirdPersonPlayer>();
            medicalCamera.enabled = false;
            // Isolate channel interruption from unrelated ground movement.
            // The actual public input/health gates still run on live components.
            Set(motor, "controller", null);
            motor.enabled = true;
            var health = Health(actor, 100f);
            var hud = actor.AddComponent<AarisOfflineTacticalHUD>();
            Set(hud, "motor", motor);
            Set(hud, "medicalHealth", health);
            Set(hud, "medkits", 1);
            Call(hud, "StartHealing");
            Check(Read<bool>(hud, "healing"), "A live wounded actor can begin a medkit channel");
            health.RestoreHealth(40f);
            health.ApplyDamage(10f, null);
            Set(hud, "healEnd", Time.time - 1f);
            Call(hud, "UpdateHealing");
            Check(!Read<bool>(hud, "healing") && Read<int>(hud, "medkits") == 1 &&
                health.CurrentHealth == 130f,
                "A hit interrupts healing even when HP stays above the channel's starting HP");

            Set(health, "current", 100f);
            Call(hud, "StartHealing");
            health.TryEquipHelmet();
            Set(hud, "healEnd", Time.time - 1f);
            Call(hud, "UpdateHealing");
            Check(!Read<bool>(hud, "healing") && Read<int>(hud, "medkits") == 0 &&
                health.CurrentHealth == 175f,
                "A new uninterrupted channel consumes exactly one medkit and heals once");
            int granted = (int)Call(hud, "AddDeathCrateMedkits", int.MaxValue);
            int repeated = (int)Call(hud, "AddDeathCrateMedkits", 1);
            Check(granted == 5 && repeated == 0 && Read<int>(hud, "medkits") == 5,
                "Crate medkit grants saturate authored capacity without overflow or duplication");
            CheckMedicalReach(root, actor, motor, hud);
        }

        private static void CheckMedicalReach(Transform root, GameObject actor,
            AarisThirdPersonPlayer motor, AarisOfflineTacticalHUD hud)
        {
            Vector3 origin = new Vector3(1000f, 1000f, 1000f);
            actor.transform.position = origin;
            var capsule = actor.GetComponent<CharacterController>();
            capsule.radius = .2f;
            Set(hud, "medicalController", capsule);
            var visual = Child(root, "Temporary medical pickup");
            visual.transform.position = origin + Vector3.right * 1.8f;
            Type siteType = typeof(AarisOfflineTacticalHUD).GetNestedType("MedicalSite",
                BindingFlags.NonPublic);
            object site = Activator.CreateInstance(siteType, true);
            Set(site, "visual", visual);
            Set(site, "position", visual.transform.position);
            FieldInfo kind = siteType.GetField("kind", Private);
            kind.SetValue(site, Enum.Parse(kind.FieldType, "Medkit"));
            var wall = Child(root, "Low medical pickup divider");
            // Across this .12m thickness the standing ray stays above .576m,
            // while the crouched ray enters below .533m. Keep a real gap for
            // standing without allowing the lower stance through the divider.
            wall.transform.position = origin + new Vector3(.9f, .28f, 0f);
            var box = wall.AddComponent<BoxCollider>();
            box.size = new Vector3(.12f, .56f, 1.2f);
            foreach (float height in new[] { 1.8f, 1.2f, .5f, 1.8f })
            {
                capsule.height = height;
                capsule.center = Vector3.up * height * .5f;
                Physics.SyncTransforms();
                bool reachable = (bool)Call(hud, "CanCollectMedical", site, true);
                bool expectedReachable = height > 1.6f;
                Check(reachable == expectedReachable,
                    "Medical pickup uses current standing/crouch/prone eye height=" + height +
                    " expectedReachable=" + expectedReachable + " actualReachable=" + reachable);
            }
            wall.transform.position = origin + new Vector3(.9f, .8f, 0f);
            box.size = new Vector3(.12f, 1.6f, 1.2f);
            Physics.SyncTransforms();
            var cover = Child(root, "Medical authored cover index").AddComponent<AarisNearbyColliders>();
            Set(cover, "obstacles", new Collider[] { box });
            Set(cover, "worldBounds", new Bounds[1]);
            Set(cover, "localBoxBounds", new Bounds[1]);
            Set(cover, "worldToBox", new Matrix4x4[1]);
            Set(cover, "streamed", new bool[1]);
            Set(cover, "disabledByStreaming", new bool[1]);
            Set(cover, "probeVisited", new int[1]);
            Set(cover, "target", actor.transform);
            Call(cover, "IndexCollider", 0);
            Set(cover, "indexReady", true);
            Set(cover, "query", 1);
            Set(cover, "lastPosition", origin);
            Set(motor, "nearbyColliders", cover);
            // Awake disables an unbound streamer. The fixture has now
            // installed its real target and authored index, so admit queries.
            cover.enabled = true;
            Check(cover.isActiveAndEnabled, "Medical pickup cover index is active");
            Check(!(bool)Call(hud, "CanCollectMedical", site, true),
                "Active wall blocks actual medical pickup ray");
            box.enabled = false;
            Read<bool[]>(cover, "disabledByStreaming")[0] = true;
            Physics.SyncTransforms();
            Check(!(bool)Call(hud, "CanCollectMedical", site, true),
                "Streamed-out wall still blocks medical pickup");
            Set(hud, "medkits", 0);
            Set(hud, "medicalSitesLoaded", true);
            Read<IList>(hud, "medicalSites").Add(site);
            Read<IList>(hud, "activeMedicalSites").Add(site);
            Set(hud, "nextMedicalScan", Time.unscaledTime + 60f);
            Set(hud, "nextMedicalPickup", Time.unscaledTime - 1f);
            Call(hud, "StreamMedicalSites");
            Check(Read<int>(hud, "medkits") == 0 && !Read<bool>(site, "taken"),
                "Denied streamed-wall pickup neither grants medkit nor consumes its record");
            box.enabled = true;
            Read<bool[]>(cover, "disabledByStreaming")[0] = false;
            Physics.SyncTransforms();
            Check(!(bool)Call(hud, "CanCollectMedical", site, true),
                "Re-enabled wall remains a medical pickup barrier");
            wall.SetActive(false);
            Physics.SyncTransforms();
            Check((bool)Call(hud, "CanCollectMedical", site, true),
                "Removing wall restores medical reach while own capsule is ignored");
            Set(hud, "nextMedicalPickup", Time.unscaledTime - 1f);
            Call(hud, "StreamMedicalSites");
            Check(Read<int>(hud, "medkits") == 1 && Read<bool>(site, "taken"),
                "Reachable medical pickup grants exactly one medkit and consumes its record");
        }
    }
}
#endif
