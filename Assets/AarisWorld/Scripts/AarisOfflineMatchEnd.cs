using System;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace Aaris.MapReview
{
    [DisallowMultipleComponent, RequireComponent(typeof(AarisOfflineHealth))]
    public sealed class AarisOfflineMatchEnd : MonoBehaviour
    {
        private AarisOfflineHealth health;
        private Button restartButton;
        private Text restartLabel;
        private float previousTimeScale;
        private bool previousAudioPause, pausedForDefeat;

        private void Awake()
        {
            health = GetComponent<AarisOfflineHealth>();
            health.Died += EndMatch;
            if (health.IsDead) EndMatch(health);
        }

        public bool IsFinished => pausedForDefeat;

        private void EndMatch(AarisOfflineHealth defeated) => FinishMatch(false);

        public void WinMatch()
        {
            if (health == null || health.IsDead) return;
            FinishMatch(true);
        }

        public void FailMatchSetup()
        {
            if (pausedForDefeat) return;
            Debug.LogWarning("Aaris BR: incomplete rival roster after all bounded passes.");
            FinishMatch(false, "MATCH UNAVAILABLE");
        }

        private void FinishMatch(bool winner, string titleOverride = null)
        {
            if (pausedForDefeat) return;
            CreateResultScreen(winner, titleOverride);
            StopGameplay();
        }

        private void StopGameplay()
        {
            previousTimeScale = Time.timeScale;
            previousAudioPause = AudioListener.pause;
            Time.timeScale = 0f;
            AudioListener.pause = true;
            pausedForDefeat = true;

            // Update still runs at timeScale 0. Stop systems that can
            // accept input or stream loot using unscaled time.
            if (TryGetComponent<AarisOfflineDrop>(out var flight)) flight.StopForResult();
            Disable(GetComponent<AarisThirdPersonPlayer>());
            Disable(GetComponent<AarisBattleActions>());
            Disable(GetComponent<AarisWeaponInventory>());
            Disable(GetComponent<AarisOfflineGlooWall>());
            Disable(GetComponent<AarisOfflineTacticalHUD>());
            Disable(GetComponent<AarisVehicleSession>());
            Disable(GetComponent<AarisTacticalAwareness>());
            Disable(GetComponent<AarisCombatFeedbackHUD>());
            Disable(FindFirstObjectByType<AarisWeaponLootWorld>());
            var hud = FindFirstObjectByType<AarisBattleHUD>();
            if (hud != null) hud.gameObject.SetActive(false);
            var weaponHud = FindFirstObjectByType<AarisWeaponHUD>();
            if (weaponHud != null) weaponHud.gameObject.SetActive(false);
        }

        private static void Disable(Behaviour behaviour)
        {
            if (behaviour != null) behaviour.enabled = false;
        }

        private GameObject CreateScreen(string name, out GameObject shade)
        {
            var overlay = new GameObject(name, typeof(RectTransform),
                typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            overlay.transform.SetParent(transform, false);
            var canvas = overlay.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 500;
            var scaler = overlay.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(960f, 540f);
            scaler.matchWidthOrHeight = .5f;

            // The full-screen graphic prevents touches reaching a lower HUD.
            shade = new GameObject("Shade", typeof(RectTransform), typeof(Image));
            shade.transform.SetParent(overlay.transform, false);
            Fill(shade.GetComponent<RectTransform>());
            shade.GetComponent<Image>().color = new Color(.04f, .06f, .08f, .92f);
            return overlay;
        }

        private void CreateResultScreen(bool winner, string titleOverride)
        {
            var overlay = CreateScreen(winner ? "Victory Screen" : "Defeat Screen", out var shade);
            var title = MakeText(shade.transform,
                titleOverride ?? (winner ? "VICTORY" : "DEFEATED"), 42);
            title.rectTransform.sizeDelta = new Vector2(
                titleOverride == null ? 400f : 670f, 70f);
            title.rectTransform.anchoredPosition = new Vector2(0f, 36f);

            var action = new GameObject("Play Again", typeof(RectTransform), typeof(Image), typeof(Button));
            action.transform.SetParent(shade.transform, false);
            var rect = action.GetComponent<RectTransform>();
            rect.sizeDelta = new Vector2(220f, 60f);
            rect.anchoredPosition = new Vector2(0f, -43f);
            var image = action.GetComponent<Image>();
            image.color = new Color(.23f, .36f, .42f);
            restartButton = action.GetComponent<Button>();
            restartButton.targetGraphic = image;
            restartButton.onClick.AddListener(Restart);
            bool hasLobby = gameObject.scene.path == AarisMatchLoading.WorldScenePath &&
                SceneUtility.GetBuildIndexByScenePath(AarisMatchLoading.LaunchScenePath) >= 0;
            restartLabel = MakeText(action.transform, hasLobby ? "BACK TO LOBBY" : "PLAY AGAIN", 22);
            Fill(restartLabel.rectTransform);
            var director = AarisOfflineBRDirector.ForPlayer(transform);
            int place = winner ? 1 : director != null ? director.CurrentPlacement : 0;
            float survived = director != null ? director.MatchElapsed : 0f;
            if (director != null) director.HideMatchStatus();
            overlay.AddComponent<AarisMatchResultPolish>().Initialize(winner, titleOverride == null, place, survived);
            AarisHudGlyphs.ApplyCanvasShader(overlay.transform);
        }

        private static void Fill(RectTransform rect)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
        }

        private static Text MakeText(Transform parent, string message, int size)
        {
            var obj = new GameObject(message, typeof(RectTransform), typeof(Text));
            obj.transform.SetParent(parent, false);
            var label = obj.GetComponent<Text>();
            label.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            label.fontSize = size;
            label.alignment = TextAnchor.MiddleCenter;
            label.color = Color.white;
            label.raycastTarget = false;
            label.text = message;
            return label;
        }

        private void Restart()
        {
            if (!restartButton.IsInteractable()) return;
            restartButton.interactable = false;
            restartLabel.text = "LOADING";
            if (TryLoadNextScene(requireLobby: false))
            {
                ResetForNewMatch();
                return;
            }
            restartLabel.text = "RETRY";
            restartButton.interactable = true;
        }

        internal bool TryLeaveToLobby()
        {
            // A stale confirmation must never dismiss a result or restart
            // the island. Keep playing if the lobby could not be queued.
            if (!isActiveAndEnabled || IsFinished || health == null || health.IsDead ||
                Time.timeScale <= 0f || !TryLoadNextScene(requireLobby: true)) return false;
            StopGameplay();
            var overlay = CreateScreen("Returning to lobby", out var shade);
            var label = MakeText(shade.transform, "RETURNING TO LOBBY", 26);
            Fill(label.rectTransform);
            AarisHudGlyphs.ApplyCanvasShader(overlay.transform);
            ResetForNewMatch();
            return true;
        }

        private bool TryLoadNextScene(bool requireLobby)
        {
            try
            {
                var current = gameObject.scene;
                int nextScene = current.buildIndex;
                // Unload the last match before starting the next heavy world load.
                // Keep fixture scenes and older build profiles replayable.
                if (current.path == AarisMatchLoading.WorldScenePath)
                {
                    int launch = SceneUtility.GetBuildIndexByScenePath(AarisMatchLoading.LaunchScenePath);
                    if (launch >= 0) nextScene = launch;
                    else if (requireLobby) return false;
                }
                else if (requireLobby) return false;
                return nextScene >= 0 && SceneManager.LoadSceneAsync(nextScene, LoadSceneMode.Single) != null;
            }
            catch (Exception error) when (error is ArgumentException || error is UnityException ||
                error is InvalidOperationException)
            {
                Debug.LogWarning("Aaris scene transition failed: " + error.GetType().Name);
                return false;
            }
        }

        private void ResetForNewMatch()
        {
            var director = AarisOfflineBRDirector.ForPlayer(transform);
            if (director != null) director.ResetTacticalForNewMatch();
            AarisTacticalAwareness.ResetForNewMatch();
            var tactical = GetComponent<AarisOfflineTacticalHUD>();
            if (tactical != null) tactical.ResetForNewMatch();
        }

        private void OnDestroy()
        {
            if (health != null) health.Died -= EndMatch;
            if (!pausedForDefeat) return;
            Time.timeScale = previousTimeScale;
            AudioListener.pause = previousAudioPause;
        }
    }
}
