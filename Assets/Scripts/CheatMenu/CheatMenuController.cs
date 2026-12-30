using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

[DefaultExecutionOrder(-960)]
[DisallowMultipleComponent]
public sealed class CheatMenuController : MonoBehaviour
{
    private const int WindowId = 948271;
    private const float DefaultWindowWidth = 430f;
    private const float DefaultWindowHeight = 620f;

    private enum CheatTab
    {
        RoundCheats,
        CameraPan,
        TrailerTools
    }

    private enum AutoThrowStyle
    {
        Random,
        Straight,
        HookLeft,
        HookRight,
        WideCurveLeft,
        WideCurveRight,
        SCurve,
        AimAtPins
    }

    public static CheatMenuController Instance { get; private set; }

    public static bool IsOpen => Instance != null && Instance._isOpen;

    public static bool IsBlockingGameplayInput
    {
        get
        {
            if (Instance == null || Instance._bypassInputBlockDuringCheatAction) return false;
            if (Instance._isOpen && (Instance._isPointerOverWindow || Instance._isDraggingWindow))
                return true;
            if (Instance._cameraRig != null &&
                (Instance._cameraRig.FreeCamEnabled || Instance._cameraRig.IsRightMouseLooking))
                return true;
            return false;
        }
    }

    [Header("Hotkey")]
    [SerializeField] private KeyCode toggleKey = KeyCode.L;
    [SerializeField] private KeyCode autoThrowKey = KeyCode.K;

    private bool _autoThrowHotkeyEnabled = true;
    private AutoThrowStyle _autoThrowStyle = AutoThrowStyle.Random;
    private float _autoThrowPower = 0.9f;
    private float _autoThrowCurveStrength = 2.2f;
    private float _autoThrowStartXOffset = 0f;

    private bool _isOpen;
    private CheatTab _activeTab = CheatTab.RoundCheats;
    private Rect _windowRect = new Rect(24f, 24f, DefaultWindowWidth, DefaultWindowHeight);
    private Vector2 _scrollPosition;
    private bool _isPointerOverWindow;
    private bool _isDraggingWindow;
    private bool _bypassInputBlockDuringCheatAction;
    private string _statusMessage = "";
    private float _statusMessageUntil;

    // Numeric input buffers
    private string _customTicketInput = "25";
    private string _customScoreInput = "100";
    private bool _showCardSpawnerList;
    private bool _showGameCameraPresets;

    // Scene references
    private RoundStateManager _roundManager;
    private TrailerCameraRig _cameraRig;
    private readonly List<CardDataSO> _cachedCards = new List<CardDataSO>();

    // Trailer state
    private float _defaultFixedDeltaTime = 0.02f;
    private float _desiredTimeScale = 1f;
    private bool _timeScaleOverridden;
    private bool _hideGameHud;
    private readonly Dictionary<Canvas, bool> _hiddenCanvases = new Dictionary<Canvas, bool>();
    private bool _cardsHidden;
    private CanvasGroup _visualCardsCanvasGroup;
    private float _savedVisualCardsAlpha = 1f;
    private bool _savedVisualCardsInteractable = true;
    private bool _savedVisualCardsBlocksRaycasts = true;
    private bool _hideCursorWhenClosed;
    private bool _audioMuted;
    private float _savedAudioListenerVolume = 1f;
    private float _sfxVolume = 1f;
    private float _musicVolume = 1f;

    // IMGUI Styles
    private bool _stylesBuilt;
    private GUIStyle _windowStyle;
    private GUIStyle _headerStyle;
    private GUIStyle _boxStyle;
    private GUIStyle _buttonStyle;
    private GUIStyle _activeButtonStyle;
    private GUIStyle _dangerButtonStyle;
    private GUIStyle _tabStyle;
    private GUIStyle _tabActiveStyle;
    private GUIStyle _labelStyle;
    private GUIStyle _mutedLabelStyle;
    private GUIStyle _badgeStyle;
    private Texture2D _texWindowBg;
    private Texture2D _texBoxBg;
    private Texture2D _texBtnNormal;
    private Texture2D _texBtnHover;
    private Texture2D _texBtnActive;
    private Texture2D _texAccentNormal;
    private Texture2D _texAccentHover;
    private Texture2D _texDangerNormal;
    private Texture2D _texDangerHover;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticState()
    {
        Instance = null;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void AutoBootstrap()
    {
        if (Instance != null) return;

        CheatMenuController existing = FindFirstObjectByType<CheatMenuController>();
        if (existing != null)
        {
            Instance = existing;
            return;
        }

        GameObject host = new GameObject("CheatMenu");
        DontDestroyOnLoad(host);
        host.AddComponent<CheatMenuController>();
    }

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;
        DontDestroyOnLoad(gameObject);

        _defaultFixedDeltaTime = Time.fixedDeltaTime > 0f ? Time.fixedDeltaTime : 0.02f;
        _savedAudioListenerVolume = AudioListener.volume;

        _cameraRig = GetComponent<TrailerCameraRig>();
        if (_cameraRig == null) _cameraRig = gameObject.AddComponent<TrailerCameraRig>();

        SceneManager.sceneLoaded += OnSceneLoaded;
        RefreshSceneReferences();
    }

    private void OnDestroy()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        RestoreAllTrailerOverrides(silent: true);
        DestroyStyleTextures();
        if (Instance == this) Instance = null;
    }

    private void OnApplicationQuit()
    {
        RestoreAllTrailerOverrides(silent: true);
    }

    private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        RestoreHiddenCanvases();
        _cardsHidden = false;
        _visualCardsCanvasGroup = null;
        if (_timeScaleOverridden)
        {
            ApplyTimeScale(1f);
        }
        _cameraRig?.OnSceneChanged();
        RefreshSceneReferences();
    }

    private void RefreshSceneReferences()
    {
        _roundManager = FindFirstObjectByType<RoundStateManager>();
        _cameraRig?.BindSceneReferences(_roundManager);
        RebuildCardCache();
    }

    private void RebuildCardCache()
    {
        _cachedCards.Clear();
        HashSet<CardDataSO> seen = new HashSet<CardDataSO>();

        if (_roundManager != null && _roundManager.shopCardsToPickFrom != null)
        {
            foreach (CardDataSO card in _roundManager.shopCardsToPickFrom)
            {
                if (card != null && seen.Add(card)) _cachedCards.Add(card);
            }
        }

        if (DeckManager.Instance != null)
        {
            List<CardDataSO> starting = DeckManager.Instance.GetStartingDeck();
            if (starting != null)
            {
                foreach (CardDataSO card in starting)
                {
                    if (card != null && seen.Add(card)) _cachedCards.Add(card);
                }
            }
        }

        _cachedCards.Sort((a, b) => string.Compare(GetCardLabel(a), GetCardLabel(b), StringComparison.OrdinalIgnoreCase));
    }

    private void Update()
    {
        // Strictly toggle ONLY with the configured hotkey ("L").
        if (Input.GetKeyDown(toggleKey))
        {
            _isOpen = !_isOpen;
            if (_isOpen)
            {
                if (_roundManager == null) RefreshSceneReferences();
                ClampWindowToScreen();
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
            }
            else
            {
                _isPointerOverWindow = false;
                _isDraggingWindow = false;
                if (_hideCursorWhenClosed)
                {
                    Cursor.visible = false;
                }
            }
        }

        if (_isOpen)
        {
            Vector2 guiMouse = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
            _isPointerOverWindow = _windowRect.Contains(guiMouse);
            if (!Input.GetMouseButton(0)) _isDraggingWindow = false;
            else if (_isPointerOverWindow) _isDraggingWindow = true;
        }
        else
        {
            _isPointerOverWindow = false;
            _isDraggingWindow = false;
            if (_hideCursorWhenClosed && Cursor.visible)
            {
                Cursor.visible = false;
            }
        }

        if (_cameraRig != null)
        {
            _cameraRig.ProcessInput(_isOpen && _isPointerOverWindow);
        }

        if (_autoThrowHotkeyEnabled && Input.GetKeyDown(autoThrowKey) && !IsPauseMenuActive())
        {
            TriggerAutoThrowBall();
        }

        if (_timeScaleOverridden && !IsPauseMenuActive())
        {
            if (!Mathf.Approximately(Time.timeScale, _desiredTimeScale))
            {
                Time.timeScale = _desiredTimeScale;
            }
        }
    }

    private void OnGUI()
    {
        if (!_isOpen) return;

        EnsureStyles();
        ClampWindowToScreen();

        GUI.depth = -1000;
        _windowRect = GUI.Window(WindowId, _windowRect, DrawWindowContents, "CHEAT & TRAILER MENU  [Press L to Close]", _windowStyle);
    }

    private void DrawWindowContents(int id)
    {
        if (_roundManager == null) RefreshSceneReferences();

        GUILayout.Space(4f);
        DrawTabBar();
        GUILayout.Space(6f);

        if (!string.IsNullOrEmpty(_statusMessage) && Time.unscaledTime <= _statusMessageUntil)
        {
            GUILayout.BeginVertical(_boxStyle);
            GUILayout.Label(_statusMessage, _badgeStyle);
            GUILayout.EndVertical();
            GUILayout.Space(4f);
        }

        _scrollPosition = GUILayout.BeginScrollView(_scrollPosition, GUILayout.ExpandHeight(true));

        switch (_activeTab)
        {
            case CheatTab.RoundCheats:
                DrawRoundCheatsTab();
                break;
            case CheatTab.CameraPan:
                DrawCameraPanTab();
                break;
            case CheatTab.TrailerTools:
                DrawTrailerToolsTab();
                break;
        }

        GUILayout.EndScrollView();

        // Draggable title bar only (no close button; hotkey L is the sole open/close trigger).
        GUI.DragWindow(new Rect(0f, 0f, _windowRect.width, 28f));
    }

    private void DrawTabBar()
    {
        GUILayout.BeginHorizontal();
        DrawTabButton("Round Cheats", CheatTab.RoundCheats);
        DrawTabButton("Camera & Pan", CheatTab.CameraPan);
        DrawTabButton("Trailer Tools", CheatTab.TrailerTools);
        GUILayout.EndHorizontal();
    }

    private void DrawTabButton(string label, CheatTab tab)
    {
        GUIStyle style = _activeTab == tab ? _tabActiveStyle : _tabStyle;
        if (GUILayout.Button(label, style, GUILayout.Height(28f)))
        {
            _activeTab = tab;
        }
    }

    // -------------------------------------------------------------------------
    // TAB 1: ROUND CHEATS
    // -------------------------------------------------------------------------
    private void DrawRoundCheatsTab()
    {
        SessionData session = SessionData.Instance;
        RoundScore currentRoundInfo = _roundManager != null && _roundManager.roundData != null
            ? _roundManager.roundData.GetRoundInfo(session.currentRound)
            : null;
        int maxRoundIndex = _roundManager != null && _roundManager.roundData != null
            ? _roundManager.roundData.GetMaxRoundNumber()
            : 0;
        string stateName = _roundManager != null && _roundManager.currentState != null
            ? _roundManager.currentState.GetType().Name
            : "No RoundStateManager";

        // Live Session Summary
        GUILayout.BeginVertical(_boxStyle);
        GUILayout.Label("SESSION STATUS", _headerStyle);
        GUILayout.Label($"State: {stateName}", _labelStyle);
        int quota = currentRoundInfo != null ? currentRoundInfo.scoreNeededToBeat : 0;
        int maxBalls = currentRoundInfo != null ? currentRoundInfo.maxBallsAllowedToThrow : 0;
        GUILayout.Label(
            $"Round: {session.currentRound + 1} / {maxRoundIndex + 1} (idx {session.currentRound})   |   Tickets: {session.tickets}",
            _labelStyle);
        GUILayout.Label(
            $"Score: {session.currentScore} / {quota}   |   Balls Thrown: {session.ballsThrown} / {maxBalls}",
            _labelStyle);

        if (_roundManager != null && !_roundManager.HasStartedFromMenu)
        {
            GUILayout.Space(4f);
            if (GUILayout.Button("Start Run From Main Menu", _activeButtonStyle, GUILayout.Height(26f)))
            {
                RunUnblocked(() => _roundManager.ClickPlayButton());
                SetStatus("Started run.");
            }
        }
        GUILayout.EndVertical();

        GUILayout.Space(6f);

        // Tickets
        GUILayout.BeginVertical(_boxStyle);
        GUILayout.Label("TICKETS", _headerStyle);
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("+1", _buttonStyle)) ModifyTickets(1);
        if (GUILayout.Button("+5", _buttonStyle)) ModifyTickets(5);
        if (GUILayout.Button("+10", _buttonStyle)) ModifyTickets(10);
        if (GUILayout.Button("+50", _buttonStyle)) ModifyTickets(50);
        if (GUILayout.Button("+100", _buttonStyle)) ModifyTickets(100);
        if (GUILayout.Button("Zero", _dangerButtonStyle)) SetTickets(0);
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        GUILayout.Label("Amount:", _labelStyle, GUILayout.Width(58f));
        _customTicketInput = SanitizeIntField(GUILayout.TextField(_customTicketInput, GUILayout.Width(80f)));
        if (GUILayout.Button("Add", _buttonStyle))
        {
            if (int.TryParse(_customTicketInput, out int val)) ModifyTickets(val);
        }
        if (GUILayout.Button("Set", _buttonStyle))
        {
            if (int.TryParse(_customTicketInput, out int val)) SetTickets(val);
        }
        GUILayout.EndHorizontal();
        GUILayout.EndVertical();

        GUILayout.Space(6f);

        // Score & Quota
        GUILayout.BeginVertical(_boxStyle);
        GUILayout.Label("SCORE & QUOTA", _headerStyle);
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("+10", _buttonStyle)) ModifyScore(10);
        if (GUILayout.Button("+50", _buttonStyle)) ModifyScore(50);
        if (GUILayout.Button("+100", _buttonStyle)) ModifyScore(100);
        if (GUILayout.Button("+500", _buttonStyle)) ModifyScore(500);
        if (GUILayout.Button("Meet Quota", _activeButtonStyle)) MeetRoundQuota();
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        GUILayout.Label("Score:", _labelStyle, GUILayout.Width(58f));
        _customScoreInput = SanitizeIntField(GUILayout.TextField(_customScoreInput, GUILayout.Width(80f)));
        if (GUILayout.Button("Add", _buttonStyle))
        {
            if (int.TryParse(_customScoreInput, out int val)) ModifyScore(val);
        }
        if (GUILayout.Button("Set", _buttonStyle))
        {
            if (int.TryParse(_customScoreInput, out int val)) SetScore(val);
        }
        GUILayout.EndHorizontal();
        GUILayout.EndVertical();

        GUILayout.Space(6f);

        // Round Progression & State Control
        GUILayout.BeginVertical(_boxStyle);
        GUILayout.Label("ROUND & PHASE CONTROL", _headerStyle);

        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Instant Win Round -> Shop", _activeButtonStyle, GUILayout.Height(26f)))
            InstantWinCurrentRound();
        if (GUILayout.Button("Next Round", _buttonStyle, GUILayout.Height(26f)))
            JumpToRound(Mathf.Min(maxRoundIndex, session.currentRound + 1));
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Pin Placement", _buttonStyle)) SwitchToPhase(PhaseShortcut.PinPlacement);
        if (GUILayout.Button("Throw Ball", _buttonStyle)) SwitchToPhase(PhaseShortcut.ThrowBall);
        if (GUILayout.Button("Open Shop", _buttonStyle)) SwitchToPhase(PhaseShortcut.Shop);
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Reset Balls Thrown", _buttonStyle)) ResetBallsThrown();
        if (GUILayout.Button("+1 Ball on Ramp", _buttonStyle)) SpawnExtraBallOnRamp();
        if (GUILayout.Button("Finish Throw", _buttonStyle)) ForceFinishActiveThrow();
        GUILayout.EndHorizontal();

        if (_roundManager != null && _roundManager.roundData != null && _roundManager.roundData.rounds != null &&
            _roundManager.roundData.rounds.Count > 0)
        {
            GUILayout.Space(4f);
            GUILayout.Label("Jump to Round (* = Boss):", _mutedLabelStyle);
            int cols = 5;
            int total = _roundManager.roundData.rounds.Count;
            for (int i = 0; i < total; i += cols)
            {
                GUILayout.BeginHorizontal();
                for (int c = 0; c < cols && (i + c) < total; c++)
                {
                    RoundScore rs = _roundManager.roundData.rounds[i + c];
                    if (rs == null) continue;
                    bool isBoss = rs.roundNumber == 4 || _roundManager.roundData.IsLastRound(rs.roundNumber);
                    string lbl = isBoss ? $"R{rs.roundNumber + 1}*" : $"R{rs.roundNumber + 1}";
                    GUIStyle style = rs.roundNumber == session.currentRound ? _activeButtonStyle : _buttonStyle;
                    if (GUILayout.Button(lbl, style))
                    {
                        JumpToRound(rs.roundNumber);
                    }
                }
                GUILayout.EndHorizontal();
            }
        }
        GUILayout.EndVertical();

        GUILayout.Space(6f);

        // Auto-Throw Ball (Hotkey K)
        DrawAutoThrowSection();

        GUILayout.Space(6f);

        // Cards, Pins & Shop
        GUILayout.BeginVertical(_boxStyle);
        GUILayout.Label("CARDS, PINS & SHOP", _headerStyle);

        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Draw +1 Card", _buttonStyle)) DrawCards(1);
        if (GUILayout.Button("Draw +3 Cards", _buttonStyle)) DrawCards(3);
        if (GUILayout.Button("Free Shop Reroll", _buttonStyle)) FreeShopReroll();
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Knock Down All Pins", _buttonStyle)) KnockDownAllPins();
        if (GUILayout.Button("Clear All Pins", _dangerButtonStyle)) ClearAllPins();
        GUILayout.EndHorizontal();

        GUIStyle cardsToggleStyle = _cardsHidden ? _dangerButtonStyle : _activeButtonStyle;
        if (GUILayout.Button(_cardsHidden ? "Cards: OFF (Click to Turn ON)" : "Cards: ON (Click to Turn OFF)", cardsToggleStyle, GUILayout.Height(24f)))
        {
            SetCardsHidden(!_cardsHidden);
        }

        GUILayout.Space(4f);
        if (GUILayout.Button(_showCardSpawnerList ? "Hide Card Spawner" : $"Spawn Specific Card ({_cachedCards.Count})", _buttonStyle))
        {
            _showCardSpawnerList = !_showCardSpawnerList;
            if (_showCardSpawnerList && _cachedCards.Count == 0) RebuildCardCache();
        }

        if (_showCardSpawnerList)
        {
            if (_cachedCards.Count == 0)
            {
                GUILayout.Label("No CardDataSO entries found in RoundStateManager or DeckManager.", _mutedLabelStyle);
            }
            else
            {
                for (int i = 0; i < _cachedCards.Count; i++)
                {
                    CardDataSO card = _cachedCards[i];
                    if (card == null) continue;
                    GUILayout.BeginHorizontal();
                    GUILayout.Label(GetCardLabel(card), _labelStyle);
                    if (GUILayout.Button("+Hand", _buttonStyle, GUILayout.Width(56f))) GiveCardToHand(card);
                    if (GUILayout.Button("+Deck", _buttonStyle, GUILayout.Width(56f))) GiveCardToDeck(card);
                    GUILayout.EndHorizontal();
                }
            }
        }
        GUILayout.EndVertical();
    }

    // -------------------------------------------------------------------------
    // TAB 2: CAMERA & PAN (TRAILER TOOLS)
    // -------------------------------------------------------------------------
    private void DrawCameraPanTab()
    {
        if (_cameraRig == null) return;
        Camera cam = _cameraRig.TargetCamera;

        // Camera Control Status
        GUILayout.BeginVertical(_boxStyle);
        GUILayout.Label("CAMERA CONTROL", _headerStyle);

        if (cam != null)
        {
            Vector3 p = cam.transform.position;
            Vector3 e = cam.transform.eulerAngles;
            GUILayout.Label($"Pos: ({p.x:F2}, {p.y:F2}, {p.z:F2})   FOV: {cam.fieldOfView:F1}", _mutedLabelStyle);
            GUILayout.Label($"Rot: ({e.x:F1}, {e.y:F1}, {e.z:F1})   Mode: {GetCameraStatusLabel()}", _mutedLabelStyle);
        }
        else
        {
            GUILayout.Label("No active Camera found in scene.", _mutedLabelStyle);
        }

        GUILayout.Space(4f);
        GUILayout.BeginHorizontal();
        if (!_cameraRig.IsOverrideActive)
        {
            if (GUILayout.Button("Take Camera Control", _activeButtonStyle, GUILayout.Height(26f)))
            {
                _cameraRig.TakeCameraControl();
                SetStatus("Trailer camera override active.");
            }
        }
        else
        {
            if (GUILayout.Button("Return Camera to Game", _dangerButtonStyle, GUILayout.Height(26f)))
            {
                _cameraRig.ReleaseCameraControl(restoreSavedPose: false, moveToCurrentStateCamera: true);
                SetStatus("Returning camera to current state.");
            }
            if (GUILayout.Button("Restore Original Pose", _buttonStyle, GUILayout.Height(26f)))
            {
                _cameraRig.ReleaseCameraControl(restoreSavedPose: true, moveToCurrentStateCamera: false);
                SetStatus("Restored original game camera pose.");
            }
        }
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        GUIStyle freeCamStyle = _cameraRig.FreeCamEnabled ? _activeButtonStyle : _buttonStyle;
        if (GUILayout.Button(_cameraRig.FreeCamEnabled ? "Free-Cam: ON" : "Free-Cam: OFF", freeCamStyle, GUILayout.Height(24f)))
        {
            _cameraRig.SetFreeCamEnabled(!_cameraRig.FreeCamEnabled);
        }
        GUIStyle unscaledStyle = _cameraRig.useUnscaledTime ? _activeButtonStyle : _buttonStyle;
        if (GUILayout.Button(_cameraRig.useUnscaledTime ? "Pan in Slow-Mo: ON" : "Pan in Slow-Mo: OFF", unscaledStyle, GUILayout.Height(24f)))
        {
            _cameraRig.useUnscaledTime = !_cameraRig.useUnscaledTime;
        }
        GUILayout.EndHorizontal();

        GUILayout.Label("Controls: RMB+Drag Look | WASD Move | Q/E Down/Up | Shift Fast | Ctrl Slow | Z/X Roll | Wheel FOV", _mutedLabelStyle);

        // Lens & Free-Cam Sliders
        GUILayout.Space(4f);
        float fov = _cameraRig.CurrentFov;
        GUILayout.BeginHorizontal();
        GUILayout.Label($"FOV: {fov:F1}", _labelStyle, GUILayout.Width(86f));
        float newFov = GUILayout.HorizontalSlider(fov, 15f, 100f);
        if (!Mathf.Approximately(newFov, fov)) _cameraRig.SetFov(newFov);
        if (GUILayout.Button("Reset", _buttonStyle, GUILayout.Width(52f))) _cameraRig.ResetFov();
        GUILayout.EndHorizontal();

        float roll = _cameraRig.CurrentRoll;
        GUILayout.BeginHorizontal();
        GUILayout.Label($"Roll: {roll:F1}", _labelStyle, GUILayout.Width(86f));
        float newRoll = GUILayout.HorizontalSlider(roll, -45f, 45f);
        if (!Mathf.Approximately(newRoll, roll)) _cameraRig.SetRoll(newRoll);
        if (GUILayout.Button("0", _buttonStyle, GUILayout.Width(52f))) _cameraRig.SetRoll(0f);
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        GUILayout.Label($"Fly Speed: {_cameraRig.freeCamMoveSpeed:F1}", _labelStyle, GUILayout.Width(105f));
        _cameraRig.freeCamMoveSpeed = GUILayout.HorizontalSlider(_cameraRig.freeCamMoveSpeed, 1f, 40f);
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        GUILayout.Label($"Smoothness: {_cameraRig.freeCamSmoothness:F1}", _labelStyle, GUILayout.Width(105f));
        _cameraRig.freeCamSmoothness = GUILayout.HorizontalSlider(_cameraRig.freeCamSmoothness, 1f, 25f);
        GUILayout.EndHorizontal();
        GUILayout.EndVertical();

        GUILayout.Space(6f);

        // Shared Pan Timing / Easing / Loop Controls
        GUILayout.BeginVertical(_boxStyle);
        GUILayout.Label("CINEMATIC PAN SETTINGS", _headerStyle);

        GUILayout.BeginHorizontal();
        GUILayout.Label($"Duration: {_cameraRig.panDuration:F1}s", _labelStyle, GUILayout.Width(105f));
        _cameraRig.panDuration = GUILayout.HorizontalSlider(_cameraRig.panDuration, 0.5f, 25f);
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        GUILayout.Label($"Start Delay: {_cameraRig.panStartDelay:F1}s", _labelStyle, GUILayout.Width(105f));
        _cameraRig.panStartDelay = GUILayout.HorizontalSlider(_cameraRig.panStartDelay, 0f, 5f);
        GUILayout.EndHorizontal();
        GUILayout.Label("Tip: Set 1-2s delay, click Play, then press L to hide menu before recording.", _mutedLabelStyle);

        GUILayout.BeginHorizontal();
        GUILayout.Label("Ease:", _labelStyle, GUILayout.Width(42f));
        DrawEasingButton("Linear", TrailerCameraRig.PanEasing.Linear);
        DrawEasingButton("Smooth", TrailerCameraRig.PanEasing.SmoothStep);
        DrawEasingButton("InOut", TrailerCameraRig.PanEasing.EaseInOutCubic);
        DrawEasingButton("Out", TrailerCameraRig.PanEasing.EaseOutCubic);
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        GUILayout.Label("Loop:", _labelStyle, GUILayout.Width(42f));
        DrawLoopButton("Once", TrailerCameraRig.PanLoopMode.Once);
        DrawLoopButton("Ping-Pong", TrailerCameraRig.PanLoopMode.PingPong);
        DrawLoopButton("Loop", TrailerCameraRig.PanLoopMode.Loop);
        GUILayout.EndHorizontal();
        GUILayout.EndVertical();

        GUILayout.Space(6f);

        // A -> B Pan Shot
        GUILayout.BeginVertical(_boxStyle);
        GUILayout.Label("A -> B DOLLY / PAN SHOT", _headerStyle);

        GUILayout.BeginHorizontal();
        if (GUILayout.Button(_cameraRig.HasPointA ? "Update Start (A)" : "Set Start (A)", _buttonStyle))
        {
            _cameraRig.SetPointAFromCurrent();
            SetStatus("Captured Start Point A.");
        }
        if (GUILayout.Button(_cameraRig.HasPointB ? "Update End (B)" : "Set End (B)", _buttonStyle))
        {
            _cameraRig.SetPointBFromCurrent();
            SetStatus("Captured End Point B.");
        }
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        GUI.enabled = _cameraRig.HasPointA;
        if (GUILayout.Button("Jump A", _buttonStyle)) _cameraRig.JumpToA();
        GUI.enabled = _cameraRig.HasPointB;
        if (GUILayout.Button("Jump B", _buttonStyle)) _cameraRig.JumpToB();
        GUI.enabled = _cameraRig.HasPointA && _cameraRig.HasPointB;
        if (GUILayout.Button("Swap A<->B", _buttonStyle)) _cameraRig.SwapAB();
        GUI.enabled = true;
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        GUI.enabled = _cameraRig.HasPointA && _cameraRig.HasPointB;
        if (GUILayout.Button("Play A -> B Pan", _activeButtonStyle, GUILayout.Height(26f)))
        {
            _cameraRig.PlayABPan();
            SetStatus(_cameraRig.panStartDelay > 0f
                ? $"A->B pan starting in {_cameraRig.panStartDelay:F1}s (press L to hide menu)."
                : "Playing A->B pan.");
        }
        GUI.enabled = _cameraRig.ActiveMotion != TrailerCameraRig.MotionMode.None;
        if (GUILayout.Button(_cameraRig.IsMotionPaused ? "Resume" : "Pause", _buttonStyle, GUILayout.Height(26f), GUILayout.Width(68f)))
        {
            _cameraRig.TogglePauseMotion();
        }
        if (GUILayout.Button("Stop", _dangerButtonStyle, GUILayout.Height(26f), GUILayout.Width(58f)))
        {
            _cameraRig.StopMotion();
        }
        GUI.enabled = true;
        GUILayout.EndHorizontal();

        if (_cameraRig.HasPointA && _cameraRig.HasPointB)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label($"Scrub: {(_cameraRig.NormalizedProgress * 100f):F0}%", _labelStyle, GUILayout.Width(82f));
            float scrubbed = GUILayout.HorizontalSlider(_cameraRig.NormalizedProgress, 0f, 1f);
            if (Mathf.Abs(scrubbed - _cameraRig.NormalizedProgress) > 0.001f)
            {
                _cameraRig.ScrubTo(scrubbed);
            }
            GUILayout.EndHorizontal();
        }
        GUILayout.EndVertical();

        GUILayout.Space(6f);

        // Multi-Waypoint Camera Rail
        GUILayout.BeginVertical(_boxStyle);
        GUILayout.Label($"MULTI-WAYPOINT SPLINE RAIL ({_cameraRig.Waypoints.Count} pts)", _headerStyle);

        GUILayout.BeginHorizontal();
        if (GUILayout.Button("+ Add Current View", _buttonStyle))
        {
            _cameraRig.AddWaypointFromCurrent();
            SetStatus($"Added waypoint #{_cameraRig.Waypoints.Count}.");
        }
        GUI.enabled = _cameraRig.Waypoints.Count >= 2;
        if (GUILayout.Button("Play Rail", _activeButtonStyle))
        {
            _cameraRig.PlayWaypointRail();
            SetStatus("Playing spline camera rail.");
        }
        GUI.enabled = _cameraRig.Waypoints.Count > 0;
        if (GUILayout.Button("Clear", _dangerButtonStyle, GUILayout.Width(54f)))
        {
            _cameraRig.ClearWaypoints();
        }
        GUI.enabled = true;
        GUILayout.EndHorizontal();

        for (int i = 0; i < _cameraRig.Waypoints.Count; i++)
        {
            TrailerCameraRig.CameraPose wp = _cameraRig.Waypoints[i];
            GUILayout.BeginHorizontal();
            GUILayout.Label($"#{i + 1}  FOV {wp.fieldOfView:F0}", _labelStyle, GUILayout.Width(96f));
            if (GUILayout.Button("Go", _buttonStyle, GUILayout.Width(36f))) _cameraRig.JumpToWaypoint(i);
            if (GUILayout.Button("Set", _buttonStyle, GUILayout.Width(40f))) _cameraRig.UpdateWaypointFromCurrent(i);
            if (GUILayout.Button("^", _buttonStyle, GUILayout.Width(26f))) _cameraRig.MoveWaypoint(i, -1);
            if (GUILayout.Button("v", _buttonStyle, GUILayout.Width(26f))) _cameraRig.MoveWaypoint(i, 1);
            if (GUILayout.Button("Del", _dangerButtonStyle, GUILayout.Width(38f)))
            {
                _cameraRig.RemoveWaypoint(i);
                break;
            }
            GUILayout.EndHorizontal();
        }
        GUILayout.EndVertical();

        GUILayout.Space(6f);

        // Orbit / Turntable Shot
        GUILayout.BeginVertical(_boxStyle);
        GUILayout.Label("ORBIT / TURNTABLE SHOT", _headerStyle);

        GUILayout.BeginHorizontal();
        DrawOrbitTargetButton("Pins", TrailerCameraRig.OrbitTargetMode.PinsCenter);
        DrawOrbitTargetButton("Ball", TrailerCameraRig.OrbitTargetMode.BowlingBall);
        DrawOrbitTargetButton("Ahead", TrailerCameraRig.OrbitTargetMode.LookAheadPoint);
        DrawOrbitTargetButton("Custom", TrailerCameraRig.OrbitTargetMode.CustomPoint);
        GUILayout.EndHorizontal();

        if (GUILayout.Button("Set Orbit Pivot From Camera Aim", _buttonStyle))
        {
            _cameraRig.SetCustomOrbitPivotFromCameraForward(_cameraRig.orbitRadius);
            SetStatus($"Orbit pivot set to {_cameraRig.customOrbitPivot:F1}.");
        }

        GUILayout.BeginHorizontal();
        GUILayout.Label($"Speed: {_cameraRig.orbitSpeedDegPerSec:F0} deg/s", _labelStyle, GUILayout.Width(118f));
        _cameraRig.orbitSpeedDegPerSec = GUILayout.HorizontalSlider(_cameraRig.orbitSpeedDegPerSec, -90f, 90f);
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        GUILayout.Label($"Radius: {_cameraRig.orbitRadius:F1}", _labelStyle, GUILayout.Width(118f));
        _cameraRig.orbitRadius = GUILayout.HorizontalSlider(_cameraRig.orbitRadius, 2f, 45f);
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        GUILayout.Label($"Height: {_cameraRig.orbitHeightOffset:F1}", _labelStyle, GUILayout.Width(118f));
        _cameraRig.orbitHeightOffset = GUILayout.HorizontalSlider(_cameraRig.orbitHeightOffset, -4f, 25f);
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        bool isOrbiting = _cameraRig.ActiveMotion == TrailerCameraRig.MotionMode.Orbit;
        if (GUILayout.Button(isOrbiting ? "Restart Orbit" : "Start Orbit", _activeButtonStyle, GUILayout.Height(25f)))
        {
            _cameraRig.StartOrbit();
            SetStatus($"Orbiting {_cameraRig.orbitTargetMode}.");
        }
        GUI.enabled = isOrbiting;
        if (GUILayout.Button("Stop Orbit", _dangerButtonStyle, GUILayout.Height(25f), GUILayout.Width(96f)))
        {
            _cameraRig.StopMotion();
        }
        GUI.enabled = true;
        GUILayout.EndHorizontal();
        GUILayout.EndVertical();

        GUILayout.Space(6f);

        // Scene Camera Presets (CameraLocation)
        GUILayout.BeginVertical(_boxStyle);
        if (GUILayout.Button(_showGameCameraPresets ? "Hide Scene Camera Presets" : "Pan to Scene Camera Presets", _buttonStyle))
        {
            _showGameCameraPresets = !_showGameCameraPresets;
        }

        if (_showGameCameraPresets)
        {
            CameraPanToLocation pan = _roundManager != null ? _roundManager.cameraPanToLocation : FindFirstObjectByType<CameraPanToLocation>();
            if (pan == null || pan.cameraMappings == null || pan.cameraMappings.Count == 0)
            {
                GUILayout.Label("No CameraPanToLocation targets found in scene.", _mutedLabelStyle);
            }
            else
            {
                foreach (CameraLocationMapping mapping in pan.cameraMappings)
                {
                    if (mapping.target == null) continue;
                    GUILayout.BeginHorizontal();
                    GUILayout.Label(mapping.location.ToString(), _labelStyle);
                    if (GUILayout.Button("Pan", _buttonStyle, GUILayout.Width(48f)))
                    {
                        _cameraRig.PanToGameLocation(mapping.location);
                    }
                    if (GUILayout.Button("Snap", _buttonStyle, GUILayout.Width(50f)))
                    {
                        _cameraRig.SnapToGameLocation(mapping.location);
                    }
                    GUILayout.EndHorizontal();
                }
            }
        }
        GUILayout.EndVertical();
    }

    // -------------------------------------------------------------------------
    // TAB 3: TRAILER & SCENE TOOLS
    // -------------------------------------------------------------------------
    private void DrawTrailerToolsTab()
    {
        // Time Scale / Slow-Mo
        GUILayout.BeginVertical(_boxStyle);
        GUILayout.Label("TIME SCALE & SLOW-MOTION", _headerStyle);

        if (IsPauseMenuActive())
        {
            GUILayout.Label("Game Pause Menu is active (Esc). Resume game to use Time Scale.", _mutedLabelStyle);
        }
        else
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label($"Speed: {_desiredTimeScale:F2}x", _labelStyle, GUILayout.Width(96f));
            float newScale = GUILayout.HorizontalSlider(_desiredTimeScale, 0f, 3f);
            if (!Mathf.Approximately(newScale, _desiredTimeScale))
            {
                ApplyTimeScale(newScale);
            }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            DrawTimePreset("0x Freeze", 0f);
            DrawTimePreset("0.1x", 0.1f);
            DrawTimePreset("0.25x", 0.25f);
            DrawTimePreset("0.5x", 0.5f);
            DrawTimePreset("1x", 1f);
            DrawTimePreset("2x", 2f);
            GUILayout.EndHorizontal();
        }
        GUILayout.EndVertical();

        GUILayout.Space(6f);

        // HUD / Cursor / Visuals
        GUILayout.BeginVertical(_boxStyle);
        GUILayout.Label("CLEAN FOOTAGE & VISUALS", _headerStyle);

        GUIStyle hudStyle = _hideGameHud ? _activeButtonStyle : _buttonStyle;
        if (GUILayout.Button(_hideGameHud ? "Game UI Canvases: HIDDEN (Click to Show)" : "Hide All Game UI Canvases", hudStyle, GUILayout.Height(26f)))
        {
            SetGameHudHidden(!_hideGameHud);
        }

        GUIStyle trailerCardsStyle = _cardsHidden ? _activeButtonStyle : _buttonStyle;
        if (GUILayout.Button(_cardsHidden ? "Cards: OFF (Click to Turn ON)" : "Cards: ON (Click to Turn OFF)", trailerCardsStyle, GUILayout.Height(26f)))
        {
            SetCardsHidden(!_cardsHidden);
        }

        GUIStyle cursorStyle = _hideCursorWhenClosed ? _activeButtonStyle : _buttonStyle;
        if (GUILayout.Button(_hideCursorWhenClosed ? "Cursor When Menu Closed: HIDDEN" : "Hide Cursor When Menu Closed: OFF", cursorStyle, GUILayout.Height(26f)))
        {
            _hideCursorWhenClosed = !_hideCursorWhenClosed;
            SetStatus(_hideCursorWhenClosed ? "Cursor will hide when you press L to close menu." : "Cursor stays visible.");
        }

        if (_roundManager != null && _roundManager.postProcessingEffects != null)
        {
            bool ppActive = _roundManager.postProcessingEffects.activeSelf;
            GUIStyle ppStyle = ppActive ? _activeButtonStyle : _buttonStyle;
            if (GUILayout.Button(ppActive ? "Post Processing: ON" : "Post Processing: OFF", ppStyle, GUILayout.Height(24f)))
            {
                _roundManager.postProcessingEffects.SetActive(!ppActive);
            }
        }
        GUILayout.EndVertical();

        GUILayout.Space(6f);

        // Audio
        GUILayout.BeginVertical(_boxStyle);
        GUILayout.Label("AUDIO", _headerStyle);

        GUIStyle muteStyle = _audioMuted ? _dangerButtonStyle : _buttonStyle;
        if (GUILayout.Button(_audioMuted ? "Master Audio: MUTED (Click to Unmute)" : "Mute Master Audio", muteStyle, GUILayout.Height(25f)))
        {
            SetMasterAudioMuted(!_audioMuted);
        }

        if (GameAudio.Instance != null)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label($"SFX: {Mathf.RoundToInt(_sfxVolume * 100f)}%", _labelStyle, GUILayout.Width(86f));
            float newSfx = GUILayout.HorizontalSlider(_sfxVolume, 0f, 1f);
            if (!Mathf.Approximately(newSfx, _sfxVolume))
            {
                _sfxVolume = newSfx;
                GameAudio.Instance.SetGameplayVolume(_sfxVolume);
                GameAudio.Instance.SetUIVolume(_sfxVolume);
            }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUILayout.Label($"Music: {Mathf.RoundToInt(_musicVolume * 100f)}%", _labelStyle, GUILayout.Width(86f));
            float newMusic = GUILayout.HorizontalSlider(_musicVolume, 0f, 1f);
            if (!Mathf.Approximately(newMusic, _musicVolume))
            {
                _musicVolume = newMusic;
                GameAudio.Instance.SetMusicVolume(_musicVolume);
            }
            GUILayout.EndHorizontal();
        }
        GUILayout.EndVertical();

        GUILayout.Space(8f);

        if (GUILayout.Button("Reset All Trailer Overrides (Time, HUD, Camera, Cursor, Audio)", _dangerButtonStyle, GUILayout.Height(30f)))
        {
            RestoreAllTrailerOverrides(silent: false);
        }
    }

    // -------------------------------------------------------------------------
    // CHEAT ACTIONS
    // -------------------------------------------------------------------------
    private void ModifyTickets(int delta)
    {
        SessionData session = SessionData.Instance;
        session.tickets = Mathf.Max(0, session.tickets + delta);
        RefreshTicketDisplays();
        SetStatus($"Tickets: {session.tickets} ({(delta >= 0 ? "+" : "")}{delta})");
    }

    private void SetTickets(int amount)
    {
        SessionData session = SessionData.Instance;
        session.tickets = Mathf.Max(0, amount);
        RefreshTicketDisplays();
        SetStatus($"Tickets set to {session.tickets}.");
    }

    private void RefreshTicketDisplays()
    {
        int tickets = SessionData.Instance.tickets;
        if (InGameScoreUi.Instance != null)
        {
            InGameScoreUi.Instance.UpdateTicketText(tickets);
        }
        if (_roundManager != null && _roundManager.shopUI != null)
        {
            _roundManager.shopUI.UpdateGridTVText();
        }
    }

    private void ModifyScore(int delta)
    {
        SessionData session = SessionData.Instance;
        if (delta >= 0)
        {
            session.AddScore(delta);
        }
        else
        {
            session.currentScore = Mathf.Max(0, session.currentScore + delta);
        }
        InGameScoreUi.Instance?.UpdateYourScoreText(session.currentScore);
        SetStatus($"Score: {session.currentScore}");
    }

    private void SetScore(int value)
    {
        SessionData session = SessionData.Instance;
        int clamped = Mathf.Max(0, value);
        int delta = clamped - session.currentScore;
        if (delta > 0)
        {
            session.AddScore(delta);
        }
        else
        {
            session.currentScore = clamped;
        }
        InGameScoreUi.Instance?.UpdateYourScoreText(session.currentScore);
        SetStatus($"Score set to {session.currentScore}.");
    }

    private void MeetRoundQuota()
    {
        if (!EnsureRoundManager()) return;
        RoundScore info = _roundManager.roundData != null
            ? _roundManager.roundData.GetRoundInfo(_roundManager.sessionData.currentRound)
            : null;
        if (info == null)
        {
            SetStatus("No RoundData found for current round.");
            return;
        }

        int needed = info.scoreNeededToBeat;
        if (_roundManager.sessionData.currentScore < needed)
        {
            SetScore(needed);
        }
        SetStatus($"Score meets quota ({needed}).");
    }

    private void InstantWinCurrentRound()
    {
        if (!EnsureRunStarted()) return;
        if (_roundManager.IsGameplayPaused)
        {
            SetStatus("Unpause the game first.");
            return;
        }

        if (_roundManager.currentState == _roundManager.shopState)
        {
            RunUnblocked(() => _roundManager.SwitchState(_roundManager.roundStartState));
            SetStatus("Left shop -> started next round.");
            return;
        }

        SessionData session = _roundManager.sessionData;
        RoundScore info = _roundManager.roundData != null ? _roundManager.roundData.GetRoundInfo(session.currentRound) : null;
        if (info != null && session.currentScore < info.scoreNeededToBeat)
        {
            session.AddScore(info.scoreNeededToBeat - session.currentScore);
        }

        StopActiveRoundTransitions();

        bool isLastRound = _roundManager.roundData != null && _roundManager.roundData.IsLastRound(session.currentRound);
        if (isLastRound)
        {
            RunUnblocked(() => _roundManager.SwitchState(_roundManager.gameCompleteState));
            SetStatus("Completed final round!");
            return;
        }

        session.AddRound();
        _roundManager.ResetUiForNewRound();
        RunUnblocked(() => _roundManager.SwitchState(_roundManager.roundWinState));
        SetStatus($"Won round -> entering Shop (Round {session.currentRound + 1}).");
    }

    private void JumpToRound(int targetRound)
    {
        if (!EnsureRunStarted()) return;
        if (_roundManager.IsGameplayPaused)
        {
            SetStatus("Unpause the game first.");
            return;
        }
        if (_roundManager.roundData == null)
        {
            SetStatus("RoundData not assigned.");
            return;
        }

        RoundScore roundInfo = _roundManager.roundData.GetRoundInfo(targetRound);
        if (roundInfo == null)
        {
            SetStatus($"Round index {targetRound} not found.");
            return;
        }

        StopActiveRoundTransitions();

        _roundManager.shopUI?.ToggleShop(false);
        _roundManager.ClearPlacedPinsAndReturnCardsToDeck();
        _roundManager.gridManager?.ClearAllOccupants();
        _roundManager.spawnBossObjectsState.ResetRuntimeState();
        _roundManager.ResetLaneExploders();
        HandManager.Instance?.DiscardHand();
        DeckManager.Instance?.ShuffleDiscardIntoDeck();

        SessionData session = _roundManager.sessionData;
        session.currentRound = targetRound;
        session.RoundOverResetValues();
        session.RecordRoundReached();

        _roundManager.ClearSelectedBallForCurrentAttempt();
        _roundManager.TurnOnBallMesh(false);
        _roundManager.TurnOnButtonToClickToGetBall(false);

        if (_roundManager.ballRampSpawner != null)
        {
            _roundManager.ballRampSpawner.RemoveBallFromRamp();
            _roundManager.ballRampSpawner.SpawnBallsForRound(targetRound);
        }

        if (_roundManager.inGameScoreUi != null)
        {
            _roundManager.inGameScoreUi.RefreshHUD(0, targetRound, 0, roundInfo, _roundManager.roundData.GetMaxRoundNumber());
            _roundManager.inGameScoreUi.UpdateTicketText(session.tickets);
        }

        RunUnblocked(() => _roundManager.SwitchState(_roundManager.roundStartState));
        SetStatus($"Jumped to Round {targetRound + 1}.");
    }

    private enum PhaseShortcut
    {
        PinPlacement,
        ThrowBall,
        Shop
    }

    private void SwitchToPhase(PhaseShortcut phase)
    {
        if (!EnsureRunStarted()) return;
        if (_roundManager.IsGameplayPaused)
        {
            SetStatus("Unpause the game first.");
            return;
        }

        StopActiveRoundTransitions();

        switch (phase)
        {
            case PhaseShortcut.PinPlacement:
                _roundManager.shopUI?.ToggleShop(false);
                RunUnblocked(() => _roundManager.SwitchState(_roundManager.pinPlacementState));
                SetStatus("Switched to Pin Placement.");
                break;

            case PhaseShortcut.ThrowBall:
                _roundManager.shopUI?.ToggleShop(false);
                _roundManager.isHandDrawReady = true;
                RunUnblocked(() => _roundManager.SwitchState(_roundManager.throwingBallState));
                SetStatus("Switched to Ball Throwing.");
                break;

            case PhaseShortcut.Shop:
                RunUnblocked(() => _roundManager.SwitchState(_roundManager.shopState));
                SetStatus("Switched to Shop.");
                break;
        }
    }

    private void ResetBallsThrown()
    {
        if (!EnsureRoundManager()) return;
        _roundManager.sessionData.ballsThrown = 0;
        if (_roundManager.inGameScoreUi != null)
        {
            _roundManager.inGameScoreUi.UpdateBallsText(0, _roundManager.GetMaxBallsForCurrentRound());
        }
        if (_roundManager.ballRampSpawner != null && _roundManager.ballRampSpawner.ballsInRamp.Count == 0)
        {
            _roundManager.ballRampSpawner.SpawnBallsForRound(_roundManager.sessionData.currentRound);
        }
        SetStatus("Balls thrown reset to 0.");
    }

    private void SpawnExtraBallOnRamp()
    {
        if (!EnsureRoundManager()) return;
        if (_roundManager.ballRampSpawner != null)
        {
            _roundManager.ballRampSpawner.SpawnSingleBallOnRamp();
        }
        if (_roundManager.sessionData.ballsThrown > 0)
        {
            _roundManager.sessionData.ballsThrown--;
            _roundManager.inGameScoreUi?.UpdateBallsText(
                _roundManager.sessionData.ballsThrown,
                _roundManager.GetMaxBallsForCurrentRound());
        }
        SetStatus("Spawned extra ball on ramp.");
    }

    private void DrawAutoThrowSection()
    {
        GUILayout.BeginVertical(_boxStyle);
        GUILayout.Label($"AUTO-THROW BALL (HOTKEY: {autoThrowKey})", _headerStyle);

        GUILayout.BeginHorizontal();
        GUIStyle hotkeyStyle = _autoThrowHotkeyEnabled ? _activeButtonStyle : _buttonStyle;
        if (GUILayout.Button(_autoThrowHotkeyEnabled ? $"Hotkey {autoThrowKey}: ON" : $"Hotkey {autoThrowKey}: OFF", hotkeyStyle, GUILayout.Height(24f)))
        {
            _autoThrowHotkeyEnabled = !_autoThrowHotkeyEnabled;
            SetStatus(_autoThrowHotkeyEnabled ? $"Auto-throw hotkey ({autoThrowKey}) enabled." : $"Auto-throw hotkey ({autoThrowKey}) disabled.");
        }
        if (GUILayout.Button($"Throw Now ({autoThrowKey})", _activeButtonStyle, GUILayout.Height(24f)))
        {
            TriggerAutoThrowBall();
        }
        GUILayout.EndHorizontal();

        GUILayout.Space(3f);
        GUILayout.Label("Throw Style:", _mutedLabelStyle);
        GUILayout.BeginHorizontal();
        DrawThrowStyleButton("Random", AutoThrowStyle.Random);
        DrawThrowStyleButton("Straight", AutoThrowStyle.Straight);
        DrawThrowStyleButton("Hook L", AutoThrowStyle.HookLeft);
        DrawThrowStyleButton("Hook R", AutoThrowStyle.HookRight);
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        DrawThrowStyleButton("Wide L", AutoThrowStyle.WideCurveLeft);
        DrawThrowStyleButton("Wide R", AutoThrowStyle.WideCurveRight);
        DrawThrowStyleButton("S-Curve", AutoThrowStyle.SCurve);
        DrawThrowStyleButton("Aim Pins", AutoThrowStyle.AimAtPins);
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        GUILayout.Label($"Power: {Mathf.RoundToInt(_autoThrowPower * 100f)}%", _labelStyle, GUILayout.Width(100f));
        _autoThrowPower = GUILayout.HorizontalSlider(_autoThrowPower, 0f, 1f);
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        GUILayout.Label($"Curve: {_autoThrowCurveStrength:F1}", _labelStyle, GUILayout.Width(100f));
        _autoThrowCurveStrength = GUILayout.HorizontalSlider(_autoThrowCurveStrength, 0f, 4.5f);
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        GUILayout.Label($"Start X: {_autoThrowStartXOffset:+0.0;-0.0;0.0}", _labelStyle, GUILayout.Width(100f));
        _autoThrowStartXOffset = GUILayout.HorizontalSlider(_autoThrowStartXOffset, -3.5f, 3.5f);
        if (GUILayout.Button("0", _buttonStyle, GUILayout.Width(32f))) _autoThrowStartXOffset = 0f;
        GUILayout.EndHorizontal();

        GUILayout.EndVertical();
    }

    private void DrawThrowStyleButton(string label, AutoThrowStyle style)
    {
        GUIStyle btnStyle = _autoThrowStyle == style ? _activeButtonStyle : _buttonStyle;
        if (GUILayout.Button(label, btnStyle))
        {
            _autoThrowStyle = style;
        }
    }

    private void TriggerAutoThrowBall()
    {
        if (!EnsureRoundManager()) return;
        if (_roundManager.IsGameplayPaused || !_roundManager.HasStartedFromMenu)
        {
            SetStatus("Start a round and unpause before auto-throwing.");
            return;
        }
        if (_roundManager.ballController == null || _roundManager.throwingBallState == null)
        {
            SetStatus("BallController or ThrowingBallState missing.");
            return;
        }

        // If we are in Pin Placement, transition cleanly into ThrowingBallState first.
        if (_roundManager.currentState == _roundManager.pinPlacementState)
        {
            _roundManager.isHandDrawReady = true;
            RunUnblocked(() => _roundManager.SwitchState(_roundManager.throwingBallState));
        }

        if (_roundManager.currentState != _roundManager.throwingBallState)
        {
            SetStatus($"Cannot auto-throw during {_roundManager.currentState?.GetType().Name ?? "current state"}.");
            return;
        }

        if (_roundManager.ballController.IsLaunched)
        {
            SetStatus("Ball is already in flight.");
            return;
        }

        _roundManager.isHandDrawReady = true;

        // Auto-select a ball from the ramp if needed (and spawn one if the ramp is empty).
        if (!_roundManager.HasSelectedBallForCurrentAttempt)
        {
            if (_roundManager.ballRampSpawner != null && _roundManager.ballRampSpawner.ballsInRamp.Count == 0)
            {
                _roundManager.ballRampSpawner.SpawnSingleBallOnRamp();
            }
            RunUnblocked(() => _roundManager.ClickButtonToGetBall());
        }

        if (!_roundManager.HasSelectedBallForCurrentAttempt)
        {
            SetStatus("Could not grab a ball from the ramp.");
            return;
        }

        AutoThrowStyle chosenStyle = ResolveAutoThrowStyle(_autoThrowStyle);
        List<CurvePoint> path = BuildAutoThrowPath(chosenStyle, out string styleLabel);
        if (path == null || path.Count < 2)
        {
            SetStatus("Failed to build throw path.");
            return;
        }

        ThrowTuningDataSO tuning = _roundManager.throwingBallState.tuningData != null
            ? _roundManager.throwingBallState.tuningData
            : _roundManager.ballController.tuningData;

        float drawDuration = ComputeDrawDurationForPower(tuning, _autoThrowPower);

        bool wasCameraOverridden = _cameraRig != null && _cameraRig.IsOverrideActive;
        RunUnblocked(() => _roundManager.throwingBallState.OnDrawCompleted(path, drawDuration));
        if (wasCameraOverridden)
        {
            _roundManager.cameraFollowScript?.StopTracking();
        }

        SetStatus($"Auto-threw ball ({styleLabel}).");
    }

    private static AutoThrowStyle ResolveAutoThrowStyle(AutoThrowStyle configured)
    {
        if (configured != AutoThrowStyle.Random) return configured;

        AutoThrowStyle[] pool =
        {
            AutoThrowStyle.Straight,
            AutoThrowStyle.HookLeft,
            AutoThrowStyle.HookRight,
            AutoThrowStyle.WideCurveLeft,
            AutoThrowStyle.WideCurveRight,
            AutoThrowStyle.SCurve,
            AutoThrowStyle.AimAtPins
        };
        return pool[UnityEngine.Random.Range(0, pool.Length)];
    }

    private List<CurvePoint> BuildAutoThrowPath(AutoThrowStyle style, out string styleLabel)
    {
        styleLabel = style.ToString();
        Vector3 startPos = _roundManager.ballController.StartPos;
        ThrowTuningDataSO tuning = _roundManager.throwingBallState.tuningData != null
            ? _roundManager.throwingBallState.tuningData
            : _roundManager.ballController.tuningData;

        float startZ = startPos.z;
        float endZ = tuning != null && tuning.maxZ > startZ + 4f ? tuning.maxZ : startZ + 30f;
        float baseX = startPos.x + _autoThrowStartXOffset;
        float y = startPos.y;

        float curveAmp = _autoThrowStyle == AutoThrowStyle.Random
            ? Mathf.Max(0.8f, _autoThrowCurveStrength * UnityEngine.Random.Range(0.75f, 1.25f))
            : _autoThrowCurveStrength;

        float randomStartJitter = _autoThrowStyle == AutoThrowStyle.Random
            ? UnityEngine.Random.Range(-1.2f, 1.2f)
            : 0f;

        float targetPinX = GetStandingPinsCenterX(startPos.x);
        float aimCurveDir = UnityEngine.Random.value < 0.5f ? -1f : 1f;

        const int pointCount = 42;
        List<CurvePoint> points = new List<CurvePoint>(pointCount);

        for (int i = 0; i < pointCount; i++)
        {
            float t = i / (float)(pointCount - 1);
            float z = Mathf.Lerp(startZ, endZ, t);
            float x = baseX + randomStartJitter;

            switch (style)
            {
                case AutoThrowStyle.Straight:
                    if (_autoThrowStyle == AutoThrowStyle.Random)
                    {
                        // Slight drift so random straight throws still feel organic.
                        x += Mathf.Lerp(0f, UnityEngine.Random.Range(-0.15f, 0.15f), t);
                    }
                    break;

                case AutoThrowStyle.HookLeft:
                    // Starts slightly right, glides, then hooks sharply left near the pins.
                    x += curveAmp * 0.45f - curveAmp * Mathf.Pow(t, 2.2f);
                    break;

                case AutoThrowStyle.HookRight:
                    // Starts slightly left, glides, then hooks sharply right near the pins.
                    x += -curveAmp * 0.45f + curveAmp * Mathf.Pow(t, 2.2f);
                    break;

                case AutoThrowStyle.WideCurveLeft:
                    // Sweeps wide right mid-lane then bends back left toward center.
                    x += Mathf.Sin(t * Mathf.PI) * curveAmp - (t * curveAmp * 0.35f);
                    break;

                case AutoThrowStyle.WideCurveRight:
                    // Sweeps wide left mid-lane then bends back right toward center.
                    x += -Mathf.Sin(t * Mathf.PI) * curveAmp + (t * curveAmp * 0.35f);
                    break;

                case AutoThrowStyle.SCurve:
                    // Full S-wave across the lane.
                    x += Mathf.Sin(t * Mathf.PI * 2f) * (curveAmp * 0.65f);
                    break;

                case AutoThrowStyle.AimAtPins:
                    // Curves smoothly into the standing pins' center X.
                    float linearToPins = Mathf.Lerp(baseX, targetPinX, t);
                    float arc = Mathf.Sin(t * Mathf.PI) * (curveAmp * 0.45f) * aimCurveDir;
                    x = linearToPins + arc;
                    break;
            }

            // Keep directionIndex at 0 so BallController follows the full curve cleanly.
            points.Add(new CurvePoint
            {
                position = new Vector3(x, y, z),
                directionIndex = 0
            });
        }

        return points;
    }

    private float GetStandingPinsCenterX(float fallbackX)
    {
        if (_roundManager == null) return fallbackX;
        _roundManager.GetAllPinsInCurrentFrame(_roundManager);
        PinBase[] pins = _roundManager.allActivePinsInTheFrame;
        if (pins == null || pins.Length == 0) return fallbackX;

        float sumX = 0f;
        int count = 0;
        foreach (PinBase pin in pins)
        {
            if (pin != null && !pin.IsFallen)
            {
                sumX += pin.transform.position.x;
                count++;
            }
        }
        return count > 0 ? sumX / count : fallbackX;
    }

    private static float ComputeDrawDurationForPower(ThrowTuningDataSO tuning, float power01)
    {
        float p = Mathf.Clamp01(power01);
        if (tuning == null) return Mathf.Lerp(1.5f, 0.3f, p);

        float taperStart = tuning.totalMinTime + Mathf.Max(0f, tuning.powerFalloffDelay);
        float taperEnd = Mathf.Max(taperStart + 0.0001f, tuning.totalMaxTime);
        return Mathf.Lerp(taperEnd, taperStart, p);
    }

    private void ForceFinishActiveThrow()
    {
        if (!EnsureRoundManager()) return;
        if (_roundManager.currentState != _roundManager.throwingBallState)
        {
            SetStatus("Not currently in ThrowingBallState.");
            return;
        }
        _roundManager.throwingBallState.FinalizePinResults(_roundManager);
        RunUnblocked(() => _roundManager.SwitchState(_roundManager.roundOverState));
        SetStatus("Forced throw completion.");
    }

    private void DrawCards(int count)
    {
        if (DeckManager.Instance == null)
        {
            SetStatus("DeckManager not found.");
            return;
        }
        DeckManager.Instance.Draw(count);
        SetStatus($"Drew {count} card(s).");
    }

    private void FreeShopReroll()
    {
        if (_roundManager == null || _roundManager.shopUI == null || !_roundManager.shopUI.IsShopOpen)
        {
            SetStatus("Open the Shop first to reroll.");
            return;
        }
        _roundManager.shopUI.CheatRerollFree();
        SetStatus("Shop rerolled for free.");
    }

    private void GiveCardToHand(CardDataSO card)
    {
        if (card == null) return;
        if (HandManager.Instance == null)
        {
            SetStatus("HandManager not found.");
            return;
        }
        HandManager.Instance.AddCardToHand(card);
        SetStatus($"Added '{GetCardLabel(card)}' to hand.");
    }

    private void GiveCardToDeck(CardDataSO card)
    {
        if (card == null) return;
        if (DeckManager.Instance == null)
        {
            SetStatus("DeckManager not found.");
            return;
        }
        DeckManager.Instance.AddCardToDeck(card);
        SetStatus($"Added '{GetCardLabel(card)}' to deck.");
    }

    private void KnockDownAllPins()
    {
        if (!EnsureRoundManager()) return;
        _roundManager.GetAllPinsInCurrentFrame(_roundManager);
        PinBase[] pins = _roundManager.allActivePinsInTheFrame;
        if (pins == null || pins.Length == 0)
        {
            SetStatus("No active pins on the lane.");
            return;
        }

        _roundManager.SetPinPlacementPhysics(false);
        _roundManager.AllowPinsToFallOver(true);

        int count = 0;
        foreach (PinBase pin in pins)
        {
            if (pin == null || pin.IsFallen) continue;
            Rigidbody rb = pin.GetComponent<Rigidbody>();
            if (rb != null)
            {
                rb.isKinematic = false;
                rb.useGravity = true;
                rb.constraints = RigidbodyConstraints.None;
                rb.WakeUp();
                rb.AddForce(new Vector3(UnityEngine.Random.Range(-2f, 2f), 2f, 8f), ForceMode.Impulse);
                rb.AddTorque(new Vector3(12f, 0f, UnityEngine.Random.Range(-6f, 6f)), ForceMode.Impulse);
            }
            count++;
        }
        SetStatus($"Knocked over {count} pin(s).");
    }

    private void ClearAllPins()
    {
        if (!EnsureRoundManager()) return;
        _roundManager.ClearPlacedPinsAndReturnCardsToDeck();
        _roundManager.gridManager?.ClearAllOccupants();
        SetStatus("Cleared placed pins and returned cards to discard.");
    }

    private void StopActiveRoundTransitions()
    {
        if (_roundManager == null) return;
        _roundManager.StopAllCoroutines();
        BallController.FinishAttemptBalls(_roundManager);
        _roundManager.cameraFollowScript?.StopTracking();
        _roundManager.cameraPanToLocation?.CancelActiveMove();
        _roundManager.inGameScoreUi?.CancelCountAnimations();
        _roundManager.inGameScoreUi?.StopAllFlashing();
    }

    private bool EnsureRoundManager()
    {
        if (_roundManager == null) RefreshSceneReferences();
        if (_roundManager != null) return true;
        SetStatus("RoundStateManager not found in current scene.");
        return false;
    }

    private bool EnsureRunStarted()
    {
        if (!EnsureRoundManager()) return false;
        if (!_roundManager.HasStartedFromMenu)
        {
            RunUnblocked(() => _roundManager.ClickPlayButton());
        }
        return true;
    }

    private void RunUnblocked(Action action)
    {
        bool previous = _bypassInputBlockDuringCheatAction;
        _bypassInputBlockDuringCheatAction = true;
        try
        {
            action();
        }
        finally
        {
            _bypassInputBlockDuringCheatAction = previous;
        }
    }

    // -------------------------------------------------------------------------
    // TRAILER HELPERS
    // -------------------------------------------------------------------------
    private void ApplyTimeScale(float scale)
    {
        float clamped = Mathf.Clamp(scale, 0f, 3f);
        _desiredTimeScale = clamped;
        _timeScaleOverridden = !Mathf.Approximately(clamped, 1f);

        if (!IsPauseMenuActive())
        {
            Time.timeScale = clamped;
        }

        Time.fixedDeltaTime = clamped > 0f
            ? _defaultFixedDeltaTime * Mathf.Clamp(clamped, 0.02f, 1f)
            : _defaultFixedDeltaTime;
    }

    private void SetGameHudHidden(bool hidden)
    {
        if (hidden == _hideGameHud) return;
        _hideGameHud = hidden;

        if (hidden)
        {
            _hiddenCanvases.Clear();
            foreach (Canvas canvas in FindObjectsByType<Canvas>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (canvas == null) continue;
                _hiddenCanvases[canvas] = canvas.enabled;
                canvas.enabled = false;
            }
            SetStatus($"Hid {_hiddenCanvases.Count} Canvas(es). Press L to close menu for clean footage.");
        }
        else
        {
            RestoreHiddenCanvases();
            SetStatus("Restored Game UI Canvases.");
        }
    }

    private void RestoreHiddenCanvases()
    {
        foreach (KeyValuePair<Canvas, bool> pair in _hiddenCanvases)
        {
            if (pair.Key != null) pair.Key.enabled = pair.Value;
        }
        _hiddenCanvases.Clear();
        _hideGameHud = false;
    }

    private void SetMasterAudioMuted(bool muted)
    {
        if (muted == _audioMuted) return;
        _audioMuted = muted;
        if (muted)
        {
            _savedAudioListenerVolume = AudioListener.volume;
            AudioListener.volume = 0f;
            SetStatus("Audio muted.");
        }
        else
        {
            AudioListener.volume = _savedAudioListenerVolume > 0f ? _savedAudioListenerVolume : 1f;
            SetStatus("Audio unmuted.");
        }
    }

    private void SetCardsHidden(bool hidden)
    {
        if (hidden == _cardsHidden) return;
        _cardsHidden = hidden;

        if (_roundManager == null) RefreshSceneReferences();

        if (_roundManager != null && _roundManager.cardHand != null)
        {
            _roundManager.TurnOnCardHand(!hidden);
        }

        VisualCardsHandler visualHandler = VisualCardsHandler.instance;
        if (visualHandler == null)
        {
            GameObject tagged = GameObject.FindGameObjectWithTag("VisualCardHandler");
            if (tagged != null) visualHandler = tagged.GetComponent<VisualCardsHandler>();
        }

        if (visualHandler != null)
        {
            if (_visualCardsCanvasGroup == null)
            {
                _visualCardsCanvasGroup = visualHandler.GetComponent<CanvasGroup>();
                if (_visualCardsCanvasGroup == null)
                {
                    _visualCardsCanvasGroup = visualHandler.gameObject.AddComponent<CanvasGroup>();
                }
            }

            if (hidden)
            {
                _savedVisualCardsAlpha = _visualCardsCanvasGroup.alpha;
                _savedVisualCardsInteractable = _visualCardsCanvasGroup.interactable;
                _savedVisualCardsBlocksRaycasts = _visualCardsCanvasGroup.blocksRaycasts;

                _visualCardsCanvasGroup.alpha = 0f;
                _visualCardsCanvasGroup.interactable = false;
                _visualCardsCanvasGroup.blocksRaycasts = false;
            }
            else
            {
                _visualCardsCanvasGroup.alpha = _savedVisualCardsAlpha;
                _visualCardsCanvasGroup.interactable = _savedVisualCardsInteractable;
                _visualCardsCanvasGroup.blocksRaycasts = _savedVisualCardsBlocksRaycasts;
            }
        }

        SetStatus(hidden ? "Cards turned OFF." : "Cards turned ON.");
    }

    private void RestoreAllTrailerOverrides(bool silent)
    {
        ApplyTimeScale(1f);
        RestoreHiddenCanvases();
        if (_cardsHidden) SetCardsHidden(false);
        _hideCursorWhenClosed = false;
        Cursor.visible = true;
        if (_audioMuted) SetMasterAudioMuted(false);
        _cameraRig?.ReleaseCameraControl(restoreSavedPose: false, moveToCurrentStateCamera: !silent);
        if (!silent) SetStatus("Reset all trailer overrides.");
    }

    private bool IsPauseMenuActive()
    {
        return _roundManager != null && _roundManager.PauseController != null && _roundManager.PauseController.IsPaused;
    }

    // -------------------------------------------------------------------------
    // UI HELPERS & STYLING
    // -------------------------------------------------------------------------
    private void DrawEasingButton(string label, TrailerCameraRig.PanEasing easing)
    {
        GUIStyle style = _cameraRig.panEasing == easing ? _activeButtonStyle : _buttonStyle;
        if (GUILayout.Button(label, style)) _cameraRig.panEasing = easing;
    }

    private void DrawLoopButton(string label, TrailerCameraRig.PanLoopMode mode)
    {
        GUIStyle style = _cameraRig.panLoopMode == mode ? _activeButtonStyle : _buttonStyle;
        if (GUILayout.Button(label, style)) _cameraRig.panLoopMode = mode;
    }

    private void DrawOrbitTargetButton(string label, TrailerCameraRig.OrbitTargetMode mode)
    {
        GUIStyle style = _cameraRig.orbitTargetMode == mode ? _activeButtonStyle : _buttonStyle;
        if (GUILayout.Button(label, style)) _cameraRig.orbitTargetMode = mode;
    }

    private void DrawTimePreset(string label, float scale)
    {
        GUIStyle style = Mathf.Approximately(_desiredTimeScale, scale) ? _activeButtonStyle : _buttonStyle;
        if (GUILayout.Button(label, style)) ApplyTimeScale(scale);
    }

    private string GetCameraStatusLabel()
    {
        if (!_cameraRig.IsOverrideActive) return "Game Controlled";
        if (_cameraRig.ActiveMotion != TrailerCameraRig.MotionMode.None)
        {
            if (_cameraRig.DelayRemaining > 0f) return $"Starting in {_cameraRig.DelayRemaining:F1}s";
            return _cameraRig.IsMotionPaused ? $"{_cameraRig.ActiveMotion} (Paused)" : _cameraRig.ActiveMotion.ToString();
        }
        return _cameraRig.FreeCamEnabled ? "Free-Cam" : "Manual Override";
    }

    private static string GetCardLabel(CardDataSO card)
    {
        if (card == null) return "Unknown";
        return !string.IsNullOrWhiteSpace(card.displayName) ? card.displayName : card.name;
    }

    private static string SanitizeIntField(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        System.Text.StringBuilder sb = new System.Text.StringBuilder(raw.Length);
        for (int i = 0; i < raw.Length; i++)
        {
            char c = raw[i];
            if (char.IsDigit(c) || (c == '-' && sb.Length == 0))
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    private void SetStatus(string message)
    {
        _statusMessage = message;
        _statusMessageUntil = Time.unscaledTime + 4f;
    }

    private void ClampWindowToScreen()
    {
        float maxW = Mathf.Max(320f, Screen.width - 20f);
        float maxH = Mathf.Max(300f, Screen.height - 20f);
        _windowRect.width = Mathf.Min(DefaultWindowWidth, maxW);
        _windowRect.height = Mathf.Min(DefaultWindowHeight, maxH);
        _windowRect.x = Mathf.Clamp(_windowRect.x, 8f, Mathf.Max(8f, Screen.width - _windowRect.width - 8f));
        _windowRect.y = Mathf.Clamp(_windowRect.y, 8f, Mathf.Max(8f, Screen.height - _windowRect.height - 8f));
    }

    private void EnsureStyles()
    {
        if (_stylesBuilt && _texWindowBg != null) return;

        _texWindowBg = MakeSolidTexture(new Color(0.09f, 0.10f, 0.13f, 0.95f));
        _texBoxBg = MakeSolidTexture(new Color(0.14f, 0.16f, 0.20f, 0.92f));
        _texBtnNormal = MakeSolidTexture(new Color(0.22f, 0.25f, 0.31f, 1f));
        _texBtnHover = MakeSolidTexture(new Color(0.29f, 0.33f, 0.41f, 1f));
        _texBtnActive = MakeSolidTexture(new Color(0.18f, 0.20f, 0.25f, 1f));
        _texAccentNormal = MakeSolidTexture(new Color(0.17f, 0.50f, 0.80f, 1f));
        _texAccentHover = MakeSolidTexture(new Color(0.22f, 0.58f, 0.90f, 1f));
        _texDangerNormal = MakeSolidTexture(new Color(0.64f, 0.20f, 0.22f, 1f));
        _texDangerHover = MakeSolidTexture(new Color(0.76f, 0.25f, 0.28f, 1f));

        _windowStyle = new GUIStyle(GUI.skin.window)
        {
            fontSize = 13,
            fontStyle = FontStyle.Bold,
            padding = new RectOffset(10, 10, 28, 10)
        };
        _windowStyle.normal.background = _texWindowBg;
        _windowStyle.onNormal.background = _texWindowBg;
        _windowStyle.normal.textColor = new Color(0.95f, 0.97f, 1f, 1f);
        _windowStyle.onNormal.textColor = new Color(0.95f, 0.97f, 1f, 1f);

        _boxStyle = new GUIStyle(GUI.skin.box)
        {
            padding = new RectOffset(8, 8, 6, 8),
            margin = new RectOffset(0, 0, 2, 2)
        };
        _boxStyle.normal.background = _texBoxBg;

        _headerStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 11,
            fontStyle = FontStyle.Bold
        };
        _headerStyle.normal.textColor = new Color(0.55f, 0.82f, 1f, 1f);

        _labelStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 12,
            wordWrap = true
        };
        _labelStyle.normal.textColor = new Color(0.92f, 0.94f, 0.97f, 1f);

        _mutedLabelStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 11,
            wordWrap = true
        };
        _mutedLabelStyle.normal.textColor = new Color(0.68f, 0.72f, 0.79f, 1f);

        _badgeStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 11,
            fontStyle = FontStyle.Bold,
            wordWrap = true
        };
        _badgeStyle.normal.textColor = new Color(0.55f, 0.95f, 0.65f, 1f);

        _buttonStyle = BuildButtonStyle(_texBtnNormal, _texBtnHover, _texBtnActive, Color.white);
        _activeButtonStyle = BuildButtonStyle(_texAccentNormal, _texAccentHover, _texAccentNormal, Color.white);
        _dangerButtonStyle = BuildButtonStyle(_texDangerNormal, _texDangerHover, _texDangerNormal, Color.white);

        _tabStyle = BuildButtonStyle(_texBtnNormal, _texBtnHover, _texBtnActive, new Color(0.85f, 0.88f, 0.93f, 1f));
        _tabStyle.fontStyle = FontStyle.Bold;
        _tabActiveStyle = BuildButtonStyle(_texAccentNormal, _texAccentHover, _texAccentNormal, Color.white);
        _tabActiveStyle.fontStyle = FontStyle.Bold;

        _stylesBuilt = true;
    }

    private static GUIStyle BuildButtonStyle(Texture2D normal, Texture2D hover, Texture2D active, Color textColor)
    {
        GUIStyle style = new GUIStyle(GUI.skin.button)
        {
            fontSize = 11,
            padding = new RectOffset(6, 6, 4, 4),
            margin = new RectOffset(2, 2, 2, 2)
        };
        style.normal.background = normal;
        style.hover.background = hover;
        style.active.background = active;
        style.normal.textColor = textColor;
        style.hover.textColor = textColor;
        style.active.textColor = textColor;
        return style;
    }

    private static Texture2D MakeSolidTexture(Color color)
    {
        Texture2D tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        tex.hideFlags = HideFlags.HideAndDontSave;
        Color[] pixels = { color, color, color, color };
        tex.SetPixels(pixels);
        tex.Apply();
        return tex;
    }

    private void DestroyStyleTextures()
    {
        DestroyTex(ref _texWindowBg);
        DestroyTex(ref _texBoxBg);
        DestroyTex(ref _texBtnNormal);
        DestroyTex(ref _texBtnHover);
        DestroyTex(ref _texBtnActive);
        DestroyTex(ref _texAccentNormal);
        DestroyTex(ref _texAccentHover);
        DestroyTex(ref _texDangerNormal);
        DestroyTex(ref _texDangerHover);
        _stylesBuilt = false;
    }

    private static void DestroyTex(ref Texture2D tex)
    {
        if (tex != null)
        {
            Destroy(tex);
            tex = null;
        }
    }
}
