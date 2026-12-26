using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace Aaris.MapReview
{
    /// <summary>
    /// Read-only combat overlay. Health follows the authoritative damage receiver;
    /// aiming uses the same visibility query as gunfire. No per-hit GameObjects.
    /// </summary>
    // Sample after the motor has placed the camera and the visible rival
    // has published this frame's head pose.
    [DisallowMultipleComponent, DefaultExecutionOrder(400)]
    public sealed class AarisCombatFeedbackHUD : MonoBehaviour
    {
        private static AarisCombatFeedbackHUD instance;
        private const float HealthBarWidth = 160f;
        private static readonly string[] DamageLabels = CreateDamageLabels();
        // Cached once: no string allocations on ordinary HP hit events.
        private static readonly string[] Hp200Labels = CreateHp200Labels();
        private const int DamageNumberCapacity = 16;
        private readonly Text[] numbers = new Text[DamageNumberCapacity];
        private readonly RectTransform[] numberRects = new RectTransform[DamageNumberCapacity];
        private readonly float[] numberUntil = new float[DamageNumberCapacity];
        private readonly Vector2[] numberOrigin = new Vector2[DamageNumberCapacity];
        // Last values sent to the pooled RectTransform and CanvasRenderer.
        private readonly Vector2[] numberScaleAlpha = new Vector2[DamageNumberCapacity];
        private readonly bool[] numberHeadshots = new bool[DamageNumberCapacity];
        private struct PelletTotal
        {
            internal uint round;
            internal int victim;
            internal float loss;
        }
        private readonly PelletTotal[] pelletTotals = new PelletTotal[DamageNumberCapacity];
        private readonly Image[] crosshair = new Image[4];
        private readonly RectTransform[] crosshairRects = new RectTransform[4];
        private AarisOfflineHealth health;
        private AarisThirdPersonPlayer motor;
        private AarisBattleActions actions;
        private AarisWeaponInventory inventory;
        private AarisOfflineDrop drop;
        private Camera aimCamera;
        private Canvas canvas;
        private RectTransform canvasRect, healthSafeRoot;
        private Rect lastHealthSafeArea;
        private Vector2 lastHealthScreen;
        private float nextHealthSafeCheck;
        private Image healthFill, hitFlash, opticalRing;
        private bool lowHealth;
        private float nextHealthPulse;
        private Image lockDot, readySight, aimPoint;
        private int opticRevealStep = -1;
        private RectTransform reticleContainer;
        private Text healthText, scopeText, hitDirection;
        private float displayedHealthFillWidth = -1f, targetHealthFillWidth;
        private float nextAimCheck, nextLockedSightCheck, hitFadeUntil;
        // Rechecking a confirmed lock used to raycast through native PhysX
        // every rendered frame (60+ times/s) between 90ms acquisitions.
        // The 45ms maximum delay is presentation-only: live gun damage still
        // uses its independent authoritative camera/muzzle/cover queries.
        private const float LockedSightCheckInterval = .045f;

        internal static bool ScheduleLockedSightCheck(float now, ref float nextCheck)
        {
            if (now < nextCheck) return false;
            nextCheck = now + LockedSightCheckInterval;
            return true;
        }
        private AarisOfflineRival lockedRival;
        private AarisEquippedGun lastAimGun;
        private Camera lastAimCamera;
        private int lastAimScope = -1;
        private int numberIndex;
        private int activeNumberCount;
        private int lastHealth = -1, lastMax = -1;
        private int lastReticleTier = -1;
        private string lastScope;
        private bool lastLock, wasTracking;
        private Vector3 lastDrawnOrigin, lastDrawnDirection;
        private AarisEquippedGun bloomGun;
        private int bloomStepFrame = -1;
        private float shotBloom, baseReticleGap = 21f, reticleGap = 21f;
        private float displayedReticleGap = -1f;

        // A swipe can leave a confirmed target well before the next cover
        // check. This cheap test can only request a fresh query, never turn
        // the reticle red. Keep both the assist cone and direct body hits.
        internal static bool MayRetainAim(Ray ray, Vector3 feet, float range, float coneDegrees)
        {
            Vector3 to = feet - ray.origin;
            to.y += 1.12f;
            float along = Vector3.Dot(ray.direction, to);
            float minimum = Mathf.Cos(coneDegrees * Mathf.Deg2Rad);
            float squared = to.sqrMagnitude;
            if (along > 0f && squared <= range * range &&
                along * along > minimum * minimum * squared) return true;

            // Close head or ankle hits can lie outside the torso cone. Use
            // a standing envelope plus a horizontal bound for sideways flicks.
            to.y -= .22f;
            along = Vector3.Dot(ray.direction, to);
            if (along < -1.25f || along > range + 1.25f ||
                to.sqrMagnitude - along * along > 1.25f * 1.25f) return false;
            float x = ray.direction.x, z = ray.direction.z;
            float across = x * to.z - z * to.x;
            return across * across <= .55f * .55f * (x * x + z * z);
        }

        private static string[] CreateDamageLabels()
        {
            var labels = new string[501];
            for (int i = 0; i < labels.Length; i++) labels[i] = i.ToString();
            return labels;
        }

        private static string[] CreateHp200Labels()
        {
            var labels = new string[201];
            for (int i = 0; i < labels.Length; i++)
                labels[i] = "HP " + i + " / 200";
            return labels;
        }

        private static string ScopeHudText(int power, bool aiming)
        {
            if (!aiming) return string.Empty;
            switch (power)
            {
                case 6: return "6X ADS";
                case 4: return "4X ADS";
                case 2: return "2X ADS";
                case 1: return "NORMAL ADS";
                default: return "NO SCOPE ADS";
            }
        }

        // Only change the existing four UI strokes when the weapon tier changes.
        private void RefreshReticleGeometry(int tier)
        {
            if (lastReticleTier == tier) return;
            lastReticleTier = tier;
            // A distant body can be just a few screen pixels across. Keep
            // the sight edge and red confirmation away from its silhouette.
            float gap = tier == 0 ? 21f : tier == 1 ? 14f : tier == 2 ? 8f : tier == 4 ? 7f : 7.5f;
            float stroke = tier == 0 ? 12f : tier == 1 ? 8f : tier == 2 ? 6f : 5f;
            float thickness = tier >= 2 ? 1.25f : 2f;
            float dotScale = tier >= 4 ? .45f : tier >= 2 ? .65f : 1f;
            aimPoint.rectTransform.localScale = lockDot.rectTransform.localScale = Vector3.one * dotScale;
            baseReticleGap = reticleGap = gap;
            displayedReticleGap = -1f;
            for (int i = 0; i < crosshair.Length; i++)
            {
                RectTransform segment = crosshairRects[i];
                segment.sizeDelta = i < 2 ? new Vector2(stroke, thickness) :
                    new Vector2(thickness, stroke);
            }
        }

        internal static void NotifyAcceptedShot(GameObject owner, AarisEquippedGun gun)
        {
            if (instance == null || owner == null || instance.gameObject != owner ||
                !instance.isActiveAndEnabled || gun == null || instance.inventory == null ||
                instance.inventory.Current != gun) return;
            if (instance.bloomGun != gun)
            {
                instance.bloomGun = gun;
                instance.shotBloom = 0f;
            }
            instance.AdvanceBloom(Mathf.Clamp(Time.deltaTime, 0f, .15f));
            instance.shotBloom = Mathf.Min(20f, instance.shotBloom + gun.CombatFeel.crosshairKick);
        }

        internal static void ResetWeaponPresentation(GameObject owner)
        {
            if (instance == null || owner == null || instance.gameObject != owner) return;
            instance.shotBloom = 0f;
            instance.bloomGun = null;
            // A recycled effects root can represent a different range and
            // class even if two swaps complete before the next HUD tick.
            instance.lastAimGun = null;
        }

        private void AdvanceBloom(float dt)
        {
            int frame = Time.frameCount;
            if (bloomStepFrame == frame || dt <= 0f) return;
            bloomStepFrame = frame;
            if (shotBloom <= 0f) return;
            shotBloom *= Mathf.Exp(-14f * dt);
            if (shotBloom < .01f) shotBloom = 0f;
        }

        private void UpdateReticleSpread(AarisEquippedGun gun, int tier, bool armed)
        {
            if (bloomGun != gun || !armed)
            {
                shotBloom = 0f;
                bloomGun = gun;
            }
            float dt = Mathf.Clamp(Time.deltaTime, 0f, .15f);
            AdvanceBloom(dt);
            // Precision optics retain a thin fixed center. Hip/iron strokes
            // read actual motion and the existing stance stability authority.
            float target = tier >= 2 || !armed ? baseReticleGap : AarisCombatFeel.HipGap(
                baseReticleGap, actions != null ? actions.WeaponSpreadMultiplier : 1f,
                motor != null ? motor.PlanarSpeed : 0f,
                motor != null ? motor.JogSpeedMetresPerSecond : 4.2f,
                motor != null && motor.IsInAir, shotBloom);
            reticleGap = Mathf.Abs(reticleGap - target) < .03f ? target :
                Mathf.Lerp(reticleGap, target, 1f - Mathf.Exp(-24f * dt));
            // Quarter-pixel changes avoid rebuilding the canvas forever after
            // the visual settles. No arrays, new UI objects or per-frame text.
            float gap = Mathf.Round(reticleGap * 4f) * .25f;
            if (gap == displayedReticleGap) return;
            displayedReticleGap = gap;
            for (int i = 0; i < crosshairRects.Length; i++)
                crosshairRects[i].anchoredPosition = i == 0 ? new Vector2(-gap, 0f) :
                    i == 1 ? new Vector2(gap, 0f) :
                    i == 2 ? new Vector2(0f, -gap) : new Vector2(0f, gap);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Boot()
        {
            EnsureForPlayer(FindFirstObjectByType<AarisThirdPersonPlayer>());
        }

        internal static void EnsureForPlayer(AarisThirdPersonPlayer player)
        {
            if (player == null || player.GetComponent<AarisCombatFeedbackHUD>() != null) return;
            if (player.GetComponent<AarisOfflineHealth>() == null)
                player.gameObject.AddComponent<AarisOfflineHealth>();
            player.gameObject.AddComponent<AarisCombatFeedbackHUD>();
        }

        private void Awake()
        {
            if (instance != null && instance != this) { enabled = false; return; }
            instance = this;
            motor = GetComponent<AarisThirdPersonPlayer>();
            actions = GetComponent<AarisBattleActions>();
            health = GetComponent<AarisOfflineHealth>();
            inventory = GetComponent<AarisWeaponInventory>();
            drop = GetComponent<AarisOfflineDrop>();
            Build();
            AarisTacticalAwareness.EnsureForPlayer(motor);
            if (health != null)
            {
                health.HealthChanged += HealthChanged;
                health.Damaged += Damaged;
                HealthChanged(health);
            }
        }

        private static RectTransform Rect(Transform parent, string label,
            Vector2 anchor, Vector2 size, Vector2 offset)
        {
            var go = new GameObject(label, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var rect = go.GetComponent<RectTransform>();
            rect.anchorMin = rect.anchorMax = anchor;
            rect.sizeDelta = size;
            rect.anchoredPosition = offset;
            return rect;
        }

        private static Image Block(Transform parent, string name, Vector2 anchor,
            Vector2 size, Vector2 offset, Color color)
        {
            var rect = Rect(parent, name, anchor, size, offset);
            var graphic = rect.gameObject.AddComponent<Image>();
            graphic.color = color;
            graphic.raycastTarget = false;
            return graphic;
        }

        private static Text Label(Transform parent, string name, Vector2 anchor,
            Vector2 size, Vector2 offset, int fontSize, TextAnchor align)
        {
            var rect = Rect(parent, name, anchor, size, offset);
            var label = rect.gameObject.AddComponent<Text>();
            label.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            label.fontSize = fontSize;
            label.alignment = align;
            label.color = Color.white;
            label.raycastTarget = false;
            return label;
        }

        private void Build()
        {
            var root = new GameObject("Combat feedback", typeof(RectTransform),
                typeof(Canvas), typeof(CanvasScaler));
            // Screen-space projection needs a root canvas. A child of the
            // moving player gives screen points the player's world transform.
            if (root.scene != gameObject.scene && gameObject.scene.isLoaded)
                SceneManager.MoveGameObjectToScene(root, gameObject.scene);
            canvasRect = root.GetComponent<RectTransform>();
            canvas = root.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 186;
            var scaler = root.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(960f, 540f);
            scaler.matchWidthOrHeight = .5f;

            hitFlash = Block(root.transform, "Incoming red flash",
                new Vector2(.5f, .5f), new Vector2(4000f, 4000f),
                Vector2.zero, new Color(1f, .03f, .03f, 0f));
            // Avoid a fullscreen transparent uGUI quad and canvas dirties in
            // idle play. Only a real incoming HP hit needs this overlay.
            hitFlash.gameObject.SetActive(false);
            // Keep live HP between the two thumb areas, below interact controls.
            var hpArea = new GameObject("HP safe area", typeof(RectTransform));
            hpArea.transform.SetParent(root.transform, false);
            healthSafeRoot = hpArea.GetComponent<RectTransform>();
            healthSafeRoot.anchorMin = Vector2.zero;
            healthSafeRoot.anchorMax = Vector2.one;
            healthSafeRoot.offsetMin = healthSafeRoot.offsetMax = Vector2.zero;
            RefreshHealthSafeArea(true);
            var plate = Block(healthSafeRoot, "HP background", new Vector2(.5f, 0f),
                new Vector2(190f, 46f), new Vector2(0f, 43f),
                new Color(.04f, .075f, .095f, .88f));
            plate.sprite = AarisMobileHudStyle.SpriteFor(AarisMobileHudStyle.Icon.Plate);
            plate.type = Image.Type.Sliced;
            var track = Block(healthSafeRoot, "HP track", new Vector2(.5f, 0f),
                new Vector2(HealthBarWidth, 10f), new Vector2(0f, 31f),
                new Color(.19f, .24f, .27f, .95f));
            healthFill = Block(track.transform, "HP fill", new Vector2(0f, .5f),
                new Vector2(HealthBarWidth, 10f), Vector2.zero,
                new Color(.20f, .92f, .42f, 1f));
            // Plain uGUI images without a Sprite can ignore Image.fillAmount;
            // use explicit geometry width so the bar always visually shrinks.
            healthFill.rectTransform.pivot = new Vector2(0f, .5f);
            for (int division = 1; division < 4; division++)
                Block(track.transform, "HP quarter", new Vector2(division * .25f, .5f),
                    new Vector2(1.5f, 10f), Vector2.zero, new Color(.035f, .05f, .065f, .68f));
            healthText = Label(healthSafeRoot, "Readable HP 200", new Vector2(.5f, 0f),
                new Vector2(172f, 27f), new Vector2(0f, 51f),
                19, TextAnchor.MiddleCenter);
            healthText.fontStyle = FontStyle.Bold;
            healthText.font.RequestCharactersInTexture("HP 0123456789/", 19, FontStyle.Bold);

            var reticleRoot = Rect(root.transform, "Red lock reticle",
                new Vector2(.5f, .5f), new Vector2(60f, 60f), Vector2.zero);
            reticleRoot.gameObject.AddComponent<Canvas>();
            reticleContainer = reticleRoot;
            opticalRing = Block(reticleRoot, "Scope housing",
                new Vector2(.5f, .5f), new Vector2(174f, 174f),
                Vector2.zero, Color.white);
            opticalRing.sprite = AarisHudGlyphs.Optic;
            opticalRing.gameObject.SetActive(false);
            // Keep hip geometry independent of zoom. A contrasting rim and
            // edged strokes remain visible against both sand and foliage.
            readySight = Rect(reticleRoot, "Equipped sight", Vector2.one * .5f,
                Vector2.one * 42f, Vector2.zero).gameObject.AddComponent<AarisReadySight>();
            readySight.color = new Color(.83f, .98f, 1f, .98f);
            readySight.raycastTarget = false;
            readySight.gameObject.SetActive(false);
            // A high-contrast centre also stays legible on iron sights,
            // pale terrain and during spread recovery.
            aimPoint = Block(reticleRoot, "Aim point", Vector2.one * .5f,
                Vector2.one * 3f, Vector2.zero, Color.white);
            var keyline = aimPoint.gameObject.AddComponent<Outline>();
            keyline.effectDistance = new Vector2(.95f, -.95f);
            keyline.effectColor = new Color(.025f, .04f, .055f, .95f);
            Vector2[] positions = {
                new Vector2(-16f, 0f), new Vector2(16f, 0f),
                new Vector2(0f, -16f), new Vector2(0f, 16f)
            };
            for (int i = 0; i < crosshair.Length; i++)
            {
                crosshair[i] = Block(reticleRoot, "Reticle segment", new Vector2(.5f, .5f),
                    i < 2 ? new Vector2(10f, 3f) : new Vector2(3f, 10f),
                    positions[i], Color.white);
                crosshairRects[i] = crosshair[i].rectTransform;
                var edge = crosshair[i].gameObject.AddComponent<Outline>();
                edge.effectDistance = new Vector2(.8f, -.8f);
                edge.effectColor = keyline.effectColor;
            }
            lockDot = Block(reticleRoot, "Confirmed aim", Vector2.one * .5f,
                Vector2.one * 4f, Vector2.zero, new Color(1f, .07f, .04f, 1f));
            lockDot.sprite = AarisHudGlyphs.Knob;
            lockDot.gameObject.SetActive(false);
            reticleRoot.gameObject.SetActive(false);
            scopeText = Label(root.transform, "Scope tier", new Vector2(.5f, .5f),
                new Vector2(156f, 26f), new Vector2(0f, -48f),
                15, TextAnchor.MiddleCenter);
            hitDirection = Label(root.transform, "Incoming direction",
                new Vector2(.5f, .75f), new Vector2(240f, 32f),
                Vector2.zero, 20, TextAnchor.MiddleCenter);
            hitDirection.color = new Color(1f, .2f, .2f, 1f);
            hitDirection.gameObject.SetActive(false);

            // Keep animated combat glyphs on a child canvas, so each rise/pop
            // does not rebuild the static HP and scope canvas on mobile.
            RectTransform numberRoot = Rect(root.transform, "Damage number canvas",
                new Vector2(.5f, .5f), Vector2.zero, Vector2.zero);
            numberRoot.gameObject.AddComponent<Canvas>();
            Font damageFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            damageFont.RequestCharactersInTexture("0123456789", 26, FontStyle.Bold);
            for (int i = 0; i < numbers.Length; i++)
            {
                numbers[i] = Label(numberRoot, "Pooled damage number",
                    new Vector2(.5f, .5f), new Vector2(116f, 46f),
                    Vector2.zero, 26, TextAnchor.MiddleCenter);
                numbers[i].fontStyle = FontStyle.Bold;
                numbers[i].supportRichText = false;
                numberRects[i] = numbers[i].rectTransform;
                var outline = numbers[i].gameObject.AddComponent<Outline>();
                outline.effectColor = new Color(.025f, .018f, .018f, .86f);
                outline.effectDistance = new Vector2(.8f, -.8f);
                // Allocate the longest supported text/outline geometry during
                // HUD creation, including the native canvas vertex buffers.
                numbers[i].text = "888";
                numbers[i].canvasRenderer.SetAlpha(0f);
            }
            AarisHudGlyphs.ApplyCanvasShader(root.transform);
            scopeText.gameObject.SetActive(AarisMobileHudStyle.DetailedHud);
            Canvas.ForceUpdateCanvases();
            for (int i = 0; i < numbers.Length; i++)
                numbers[i].gameObject.SetActive(false);
        }

        // Safe-area layout changes only after a rotation/cutout change;
        // no per-frame RectTransform writes or strings in the HP hot path.
        private void RefreshHealthSafeArea(bool force)
        {
            Vector2 size = new Vector2(Screen.width, Screen.height);
            if (healthSafeRoot == null || size.x <= 0 || size.y <= 0 ||
                (!force && size == lastHealthScreen && Time.unscaledTime < nextHealthSafeCheck)) return;
            nextHealthSafeCheck = Time.unscaledTime + 0.4f;
            Rect safe = AarisMobileHudStyle.SafeArea;
            if (!force && size == lastHealthScreen && safe == lastHealthSafeArea)
                return;
            lastHealthScreen = size;
            lastHealthSafeArea = safe;
            healthSafeRoot.anchorMin = new Vector2(safe.xMin / size.x, safe.yMin / size.y);
            healthSafeRoot.anchorMax = new Vector2(safe.xMax / size.x, safe.yMax / size.y);
            healthSafeRoot.offsetMin = healthSafeRoot.offsetMax = Vector2.zero;
        }

        private void HealthChanged(AarisOfflineHealth changed)
        {
            if (changed == null || healthText == null) return;
            int current = Mathf.CeilToInt(changed.CurrentHealth);
            int max = Mathf.CeilToInt(changed.MaximumHealth);
            // Fractional HP loss must not continue to advertise a FULL bar.
            // Preserve 1 HP for a living combatant rather than rounding down
            // to 0, but show 199/200 if the actual HP fell below 200.
            if (changed.CurrentHealth < changed.MaximumHealth && current >= max)
                current = Mathf.Max(0, max - 1);
            if (current != lastHealth || max != lastMax)
            {
                lastHealth = current; lastMax = max;
                if (max == 200 && current >= 0 && current < Hp200Labels.Length)
                    healthText.text = Hp200Labels[current];
                else
                    healthText.text = "HP " + current + " / " + max;
                lowHealth = current > 0 && current <= max * .25f;
                healthFill.color = lowHealth ? new Color(1f, .20f, .12f, 1f) :
                    current <= max * .5f ? new Color(1f, .72f, .24f, 1f) :
                    new Color(.22f, .94f, .64f, 1f);
                if (!lowHealth) healthFill.canvasRenderer.SetAlpha(1f);
            }
            // Keep the actual fill width authoritative even if sub-1 HP
            // damage or healing leaves the rounded integer label unchanged.
            targetHealthFillWidth = HealthBarWidth * Mathf.Clamp01(changed.CurrentHealth /
                Mathf.Max(1f, changed.MaximumHealth));
            if (displayedHealthFillWidth < 0f) UpdateHealthFill(0f);
        }

        private void UpdateHealthFill(float deltaTime)
        {
            if (displayedHealthFillWidth == targetHealthFillWidth) return;
            float fillWidth = displayedHealthFillWidth < 0f ? targetHealthFillWidth :
                Mathf.Lerp(displayedHealthFillWidth, targetHealthFillWidth,
                    1f - Mathf.Exp(-18f * deltaTime));
            if (Mathf.Abs(fillWidth - targetHealthFillWidth) < .05f)
                fillWidth = targetHealthFillWidth;
            if (fillWidth == displayedHealthFillWidth) return;
            displayedHealthFillWidth = fillWidth;
            healthFill.rectTransform.sizeDelta = new Vector2(fillWidth, 10f);
        }

        // The weapon fires through the motor's authored camera, which need not
        // have the MainCamera tag. The red reticle, incoming-hit direction and
        // floating damage projection must use that same live camera reference.
        // Never fall back to a different active camera when the motor is present.
        private void RefreshAimCamera()
        {
            aimCamera = motor != null ? motor.AimCamera : null;
        }

        private void Damaged(AarisOfflineHealth receiver, float amount, GameObject attacker)
        {
            if (receiver != health || !AarisMobileHudStyle.DetailedHud) return;
            // The new pooled annular overlay has exact 360-degree bearings
            // and receives the immutable blast origin from the health event.
            if (AarisTacticalAwareness.IsVisible)
            {
                if (hitDirection != null) hitDirection.gameObject.SetActive(false);
                if (hitFlash != null) hitFlash.gameObject.SetActive(false);
                return;
            }
            hitFadeUntil = Time.unscaledTime + .35f;
            if (hitFlash != null && !hitFlash.gameObject.activeSelf)
                hitFlash.gameObject.SetActive(true);
            if (attacker == null) { hitDirection.gameObject.SetActive(false); return; }
            Vector3 from = attacker.transform.position - transform.position;
            from.y = 0f;
            if (from.sqrMagnitude < .001f)
            {
                // Self-inflicted damage (e.g. a grenade) has no incoming
                // bearing. Never reuse the last enemy's HIT LEFT/RIGHT label.
                hitDirection.gameObject.SetActive(false);
                return;
            }
            from.Normalize();
            // Camera-relative in independent look/strafe: screen FRONT
            // need not equal the player's body forward.
            RefreshAimCamera();
            Vector3 facing = aimCamera != null
                ? aimCamera.transform.forward : transform.forward;
            facing.y = 0f;
            if (facing.sqrMagnitude < .0001f) facing = transform.forward;
            facing.y = 0f;
            facing.Normalize();
            float side = Vector3.Dot(Vector3.Cross(Vector3.up, facing), from);
            float front = Vector3.Dot(facing, from);
            hitDirection.text = Mathf.Abs(side) > Mathf.Abs(front)
                ? (side > 0f ? "HIT RIGHT" : "HIT LEFT")
                : (front > 0f ? "HIT FRONT" : "HIT BEHIND");
            hitDirection.gameObject.SetActive(true);
        }

        public static void NotifyOutgoingDamage(GameObject attacker, float amount, bool headshot, Vector3 worldHitPosition)
            => NotifyOutgoingDamage(attacker, amount, headshot, worldHitPosition, 0, 0);

        internal static void NotifyOutgoingDamage(GameObject attacker, float amount, bool headshot,
            Vector3 worldHitPosition, uint round, int victim)
        {
            if (instance == null || attacker == null || instance.gameObject != attacker ||
                !instance.isActiveAndEnabled || amount <= 0f) return;
            AarisMobileStreamingFrameGate.MarkActivity(AarisMobileStreamingFrameGate.FrameActivity.Hit);
            instance.AddNumber(amount, headshot, worldHitPosition, round, victim);
            AarisTacticalAwareness.NotifyHit(attacker, headshot);
        }

        private void AddNumber(float amount, bool headshot, Vector3 worldHitPosition, uint round, int victim)
        {
            // Only combine pellets from the same discharge on the same body.
            // Anchor at the first visible hit and round the total once. Keep
            // HP changes, hit reactions and headshot multipliers per pellet.
            if (round != 0)
            {
                for (int i = 0; i < pelletTotals.Length; i++)
                {
                    ref PelletTotal total = ref pelletTotals[i];
                    if (total.round != round || total.victim != victim || numberUntil[i] == 0f) continue;
                    total.loss += amount;
                    numberHeadshots[i] |= headshot;
                    return;
                }
            }
            // A confirmed hit behind the camera used to borrow a default
            // crosshair location and look like damage to a visible target.
            // Project BEFORE claiming a pooled label so offscreen shotgun
            // pellets cannot evict an actually visible damage number.
            // The separate real-HP hit marker still fires through WeaponHUD.
            RefreshAimCamera();
            if (aimCamera == null || canvasRect == null) return;
            Vector3 screen = aimCamera.WorldToScreenPoint(worldHitPosition);
            Rect safe = AarisMobileHudStyle.SafeArea;
            if (screen.z <= 0f || screen.x < safe.xMin || screen.x > safe.xMax ||
                screen.y < safe.yMin || screen.y > safe.yMax) return;
            // One projection per confirmed visible hit, no per-frame work.
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(
                canvasRect, new Vector2(screen.x, screen.y), null, out Vector2 local))
                return;

            int index = numberIndex;
            numberIndex = (numberIndex + 1) % numbers.Length;
            pelletTotals[index] = new PelletTotal { round = round, victim = victim, loss = amount };
            numberHeadshots[index] = headshot;
            // Separate consecutive rounds without moving the crosshair or
            // tracking the target through cover. Leave room for the full rise
            // and the larger critical digits on cutout displays.
            Vector2 origin = local +
                new Vector2(((index % 3) - 1) * 51f, 37f + (index % 2) * 17f);
            float units = 1f / Mathf.Max(.01f, canvas.scaleFactor);
            origin.x = Mathf.Clamp(origin.x, local.x + (safe.xMin - screen.x) * units + 42f,
                local.x + (safe.xMax - screen.x) * units - 42f);
            origin.y = Mathf.Clamp(origin.y, local.y + (safe.yMin - screen.y) * units + 26f,
                local.y + (safe.yMax - screen.y) * units - 26f - 47f * AarisCombatFeel.DamageNumberSeconds);
            numberOrigin[index] = origin;
            numberRects[index].anchoredPosition = origin;
            if (numberUntil[index] == 0f) activeNumberCount++;
            numberUntil[index] = Time.unscaledTime + AarisCombatFeel.DamageNumberSeconds;
            if (round == 0) ShowNumber(index);
        }

        // Only the final total is visible. Finish inside the synchronous shot,
        // before recoil and accepted-shot callbacks, never on a later frame.
        internal static void FlushPelletNumbers(uint round)
        {
            var hud = instance;
            if (hud == null || round == 0) return;
            for (int i = 0; i < hud.pelletTotals.Length; i++)
                if (hud.pelletTotals[i].round == round && hud.numberUntil[i] != 0f)
                    hud.ShowNumber(i);
        }

        private void ShowNumber(int index)
        {
            var label = numbers[index];
            float amount = pelletTotals[index].loss;
            bool headshot = numberHeadshots[index];
            // Subtract only the floating-point noise of subtracting nearby
            // HP values. Even a tiny positive loss must show at least one.
            int rounded = Mathf.Clamp(Mathf.CeilToInt(amount - .0001f), 1, DamageLabels.Length - 1);
            label.text = DamageLabels[rounded];
            label.color = AarisCombatFeel.DamageNumberColor(headshot, amount);
            float scale = AarisCombatFeel.DamageNumberScale(0f, headshot);
            numberRects[index].localScale = Vector3.one * scale;
            label.canvasRenderer.SetAlpha(1f);
            numberScaleAlpha[index] = new Vector2(scale, 1f);
            if (!label.gameObject.activeSelf) label.gameObject.SetActive(true);
        }

        private void AnimateNumber(int index, float age)
        {
            // Position keeps rising throughout the lifetime. Pop and fade have
            // separate plateaus. Compare exactly so no animation step is lost.
            numberRects[index].anchoredPosition =
                numberOrigin[index] + Vector2.up * (age * 47f);
            ref Vector2 applied = ref numberScaleAlpha[index];
            float scale = AarisCombatFeel.DamageNumberScale(age, numberHeadshots[index]);
            if (scale != applied.x)
            {
                numberRects[index].localScale = Vector3.one * scale;
                applied.x = scale;
            }
            float alpha = AarisCombatFeel.DamageNumberAlpha(age);
            if (alpha != applied.y)
            {
                numbers[index].canvasRenderer.SetAlpha(alpha);
                applied.y = alpha;
            }
        }

        private void LateUpdate()
        {
            if (canvas == null) return;
            bool detailed = AarisMobileHudStyle.DetailedHud;
            RefreshHealthSafeArea(false);
            UpdateHealthFill(Time.unscaledDeltaTime);
            float now = Time.unscaledTime;
            // Only the fill pulses. Keep the digits opaque and avoid changing
            // the geometry of a settled bar or dirtying the entire HUD.
            if (lowHealth && now >= nextHealthPulse && Time.timeScale > 0f)
            {
                nextHealthPulse = now + 1f / 20f;
                healthFill.canvasRenderer.SetAlpha(.84f + .16f * Mathf.Cos(now * 7f));
            }
            if (hitFlash != null && hitFlash.gameObject.activeSelf)
            {
                float remaining = hitFadeUntil - now;
                if (remaining <= 0f)
                    hitFlash.gameObject.SetActive(false);
                else
                    hitFlash.color = new Color(1f, .03f, .03f,
                        Mathf.Clamp01(remaining / .35f) * .2f);
            }
            if (hitDirection != null && hitDirection.gameObject.activeSelf &&
                now >= hitFadeUntil) hitDirection.gameObject.SetActive(false);
            for (int i = 0; activeNumberCount > 0 && i < numbers.Length; i++)
            {
                if (numberUntil[i] == 0f) continue;
                var label = numbers[i];
                float remaining = numberUntil[i] - now;
                if (remaining <= 0f)
                {
                    numberUntil[i] = 0f;
                    activeNumberCount--;
                    label.gameObject.SetActive(false);
                    continue;
                }
                float age = AarisCombatFeel.DamageNumberSeconds - remaining;
                AnimateNumber(i, age);
            }
            if (inventory == null) inventory = GetComponent<AarisWeaponInventory>();
            // Keep the Red-Lock marker honest: if fire input is suspended,
            // hide the optic without hiding the authoritative HP bar.
            bool armed = inventory != null && inventory.CanShowCombatReticle &&
                (drop == null || drop.HasLanded);
            bool sightRequested = armed && (detailed || inventory.Aiming ||
                (actions != null && actions.FireHeld));
            // Drawing a gun also enables direct sight feedback on the compact
            // HUD. Only ADS and firing need the wider assist search.
            if (armed) RefreshAimCamera();
            if (sightRequested != wasTracking)
            {
                nextAimCheck = now;
                wasTracking = sightRequested;
            }
            AarisEquippedGun gun = armed ? inventory.Current : null;
            int scope = armed ? gun.Spec.scopePower : 0;
            int activeScope = armed ? inventory.ActiveScopePower : 0;
            RefreshReticleGeometry(activeScope);
            UpdateReticleSpread(gun, activeScope, armed);
            if (gun != lastAimGun || aimCamera != lastAimCamera || activeScope != lastAimScope)
            {
                nextAimCheck = now;
                nextLockedSightCheck = now;
                lastAimGun = gun;
                lastAimCamera = aimCamera;
                lastAimScope = activeScope;
            }
            bool checkedAim = false;
            if (!sightRequested || aimCamera == null || !aimCamera.isActiveAndEnabled)
            {
                if (!armed || aimCamera == null || !aimCamera.isActiveAndEnabled)
                {
                    lockedRival = null;
                    nextAimCheck = now;
                }
                else CheckDrawnSight(now, gun.Spec.rangeMetres);
            }
            else
            {
                float range = gun.Spec.rangeMetres;
                float cone = AarisEquippedGun.AimAssistCone(activeScope);
                if (lastLock && now < nextAimCheck)
                {
                    Transform view = aimCamera.transform;
                    var sight = new Ray(view.position, view.forward);
                    bool alive = lockedRival != null && lockedRival.IsAlive && lockedRival.HasVisibleBody;
                    Vector3 feet = alive ? lockedRival.transform.position : default;
                    if (!alive || !MayRetainAim(sight, feet, range, cone) ||
                        !StillInFront(sight, feet) ||
                        (ScheduleLockedSightCheck(now, ref nextLockedSightCheck) &&
                         !AarisOfflineBRDirector.CanKeepAimLock(aimCamera, transform, lockedRival, range, cone)))
                    {
                        // Resolve a new rival on this frame. Do not flash a
                        // white reticle between two exposed bodies.
                        nextAimCheck = now;
                    }
                }
                if (now >= nextAimCheck)
                {
                    checkedAim = AarisOfflineBRDirector.TryAcquireAimLock(aimCamera, transform,
                        range, cone, out _, out lockedRival);
                    nextAimCheck = now + (lockedRival != null ? .09f : LockedSightCheckInterval);
                    nextLockedSightCheck = now + LockedSightCheckInterval;
                }
                else if (lockedRival == null)
                {
                    // A moving rival can cross the centre in less than one scan
                    // interval. Skip physics unless a body could touch this ray.
                    Transform view = aimCamera.transform;
                    var ray = new Ray(view.position, view.forward);
                    if (AarisOfflineBRDirector.MayCrossReticle(ray, range) &&
                        AarisOfflineBRDirector.TryDirectAimLock(ray, transform, range, out lockedRival))
                    {
                        checkedAim = true;
                        nextAimCheck = now + .09f;
                        nextLockedSightCheck = now + LockedSightCheckInterval;
                    }
                }
            }
            bool lockOn = lockedRival != null;
            if (lockOn && checkedAim)
                AarisOfflineBRDirector.ForPlayer(transform)?.Prioritize(lockedRival, false);
            if (lockDot.gameObject.activeSelf != lockOn) lockDot.gameObject.SetActive(lockOn);
            string labelText = detailed && armed
                ? ScopeHudText(scope, inventory.Aiming) : "";
            if (scopeText.text != labelText) scopeText.text = labelText;
            bool showOptic = armed && inventory.Aiming && scope >= 2;
            bool showReadySight = armed && scope > 0 && !showOptic;
            if (readySight.gameObject.activeSelf != showReadySight)
                readySight.gameObject.SetActive(showReadySight);
            if (aimPoint.gameObject.activeSelf != !lockOn)
                aimPoint.gameObject.SetActive(!lockOn);
            if (opticalRing != null)
            {
                if (opticalRing.gameObject.activeSelf != showOptic)
                    opticalRing.gameObject.SetActive(showOptic);
                if (showOptic)
                {
                    float size = scope >= 6 ? 256f : scope == 4 ? 226f : 174f;
                    if (opticalRing.rectTransform.sizeDelta.x != size)
                        opticalRing.rectTransform.sizeDelta = new Vector2(size, size);
                    // Follow the real shoulder transition on the existing UI
                    // canvas. Never scale the actual aim point or render twice.
                    int step = motor == null ? 32 : Mathf.RoundToInt(motor.AimPresentation * 32f);
                    if (step != opticRevealStep)
                    {
                        opticRevealStep = step;
                        float progress = step / 32f;
                        opticalRing.rectTransform.localScale = Vector3.one * (.90f + .10f * progress);
                        opticalRing.canvasRenderer.SetAlpha(.38f + .62f * progress);
                    }
                }
                else opticRevealStep = -1;
            }
            if (lastLock != lockOn || lastScope != labelText)
            {
                if (lastScope != labelText)
                {
                    float labelY = showOptic ? (scope >= 6 ? -143f : scope == 4 ? -127f : -101f) : -48f;
                    scopeText.rectTransform.anchoredPosition = new Vector2(0f, labelY);
                }
                lastLock = lockOn; lastScope = labelText;
                Color color = lockOn ? new Color(1f, .12f, .10f, 1f) : Color.white;
                readySight.color = lockOn ? color : new Color(.83f, .98f, 1f, .98f);
                for (int i = 0; i < crosshair.Length; i++)
                    crosshair[i].color = color;
            }
            for (int i = 0; i < crosshair.Length; i++)
                if (crosshair[i].gameObject.activeSelf != armed)
                    crosshair[i].gameObject.SetActive(armed);
            if (reticleContainer.gameObject.activeSelf != armed)
                reticleContainer.gameObject.SetActive(armed);
        }

        private void CheckDrawnSight(float now, float range)
        {
            Transform view = aimCamera.transform;
            Ray ray = new Ray(view.position, view.forward);
            // An empty ray must not suppress a swipe across an opponent for
            // the next 100 ms. Compare against the last sampled pose so small
            // turns accumulate. A quiet camera keeps the existing deadlines.
            if (now < nextAimCheck)
            {
                if (!lastLock && (ray.origin - lastDrawnOrigin).sqrMagnitude < .08f * .08f &&
                    (ray.direction - lastDrawnDirection).sqrMagnitude < .005f * .005f) return;
                if (lockedRival != null && lockedRival.IsAlive && lockedRival.HasVisibleBody)
                {
                    Vector3 feet = lockedRival.transform.position;
                    if (MayRetainAim(ray, feet, range, 0f) && StillInFront(ray, feet)) return;
                }
            }
            lastDrawnOrigin = ray.origin;
            lastDrawnDirection = ray.direction;

            // A direct crossing is a HUD cue only. No cone search, alert,
            // target priority or ammo expenditure at rest. Empty sky and
            // scenery normally perform no physics queries.
            lockedRival = null;
            if (AarisOfflineBRDirector.MayCrossReticle(ray, range))
                AarisOfflineBRDirector.TryDirectAimLock(ray, transform, range, out lockedRival);
            nextAimCheck = now + (lockedRival != null ? LockedSightCheckInterval : .10f);
        }

        private void OnEnable()
        {
            if (canvas != null) canvas.enabled = true;
        }

        private void OnDisable()
        {
            lockedRival = null;
            nextAimCheck = 0f;
            shotBloom = 0f;
            bloomGun = null;
            if (canvas != null) canvas.enabled = false;
        }

        private bool StillInFront(Ray sight, Vector3 feet)
        {
            if (!AarisCombatFeel.InFrontOfShooter(sight.direction, feet - transform.position)) return false;
            Vector3 delta = feet + Vector3.up * 1.12f - sight.origin;
            return AarisCombatFeel.WithinAssistRadius(delta.sqrMagnitude, Vector3.Dot(sight.direction, delta));
        }

        private void OnDestroy()
        {
            if (health != null)
            {
                health.HealthChanged -= HealthChanged;
                health.Damaged -= Damaged;
            }
            if (instance == this) instance = null;
            if (canvas != null) Destroy(canvas.gameObject);
        }
    }
}
