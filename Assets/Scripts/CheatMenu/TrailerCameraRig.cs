using System;
using System.Collections.Generic;
using UnityEngine;

[DefaultExecutionOrder(1000)]
public sealed class TrailerCameraRig : MonoBehaviour
{
    public enum PanEasing
    {
        Linear,
        SmoothStep,
        EaseInOutCubic,
        EaseOutCubic,
        EaseInCubic
    }

    public enum PanLoopMode
    {
        Once,
        PingPong,
        Loop
    }

    public enum MotionMode
    {
        None,
        ABPan,
        WaypointRail,
        Orbit,
        PresetPan
    }

    public enum OrbitTargetMode
    {
        PinsCenter,
        BowlingBall,
        LookAheadPoint,
        CustomPoint
    }

    [Serializable]
    public struct CameraPose
    {
        public Vector3 position;
        public Quaternion rotation;
        public float fieldOfView;
        public string label;

        public static CameraPose Capture(Camera cam, string poseLabel = "")
        {
            if (cam == null)
            {
                return new CameraPose
                {
                    position = Vector3.zero,
                    rotation = Quaternion.identity,
                    fieldOfView = 60f,
                    label = poseLabel
                };
            }

            return new CameraPose
            {
                position = cam.transform.position,
                rotation = cam.transform.rotation,
                fieldOfView = cam.fieldOfView,
                label = poseLabel
            };
        }
    }

    [Header("Camera Control")]
    public bool useUnscaledTime = true;
    public float freeCamMoveSpeed = 12f;
    public float freeCamFastMultiplier = 3f;
    public float freeCamSlowMultiplier = 0.25f;
    public float freeCamLookSensitivity = 2.4f;
    public float freeCamSmoothness = 10f;
    public float freeCamRollSpeed = 45f;
    public float scrollFovSpeed = 12f;

    [Header("Pan & Rail Settings")]
    public float panDuration = 5f;
    public float panStartDelay = 0f;
    public PanEasing panEasing = PanEasing.EaseInOutCubic;
    public PanLoopMode panLoopMode = PanLoopMode.Once;

    [Header("Orbit Settings")]
    public OrbitTargetMode orbitTargetMode = OrbitTargetMode.PinsCenter;
    public float orbitSpeedDegPerSec = 20f;
    public float orbitRadius = 14f;
    public float orbitHeightOffset = 5f;
    public float orbitLookAtYOffset = 0.5f;
    public Vector3 customOrbitPivot = Vector3.zero;

    private Camera _camera;
    private RoundStateManager _roundManager;
    private CameraPanToLocation _cameraPan;
    private CameraFollowBallScript _cameraFollow;

    private bool _isOverrideActive;
    private bool _freeCamEnabled;
    private bool _isRightMouseLooking;
    private MotionMode _activeMotion = MotionMode.None;
    private bool _isMotionPaused;

    private CameraPose _savedGamePose;
    private bool _hasSavedGamePose;

    // Smoothed camera pose applied every LateUpdate while override is active
    private Vector3 _currentPos;
    private Vector3 _targetPos;
    private float _currentYaw;
    private float _currentPitch;
    private float _currentRoll;
    private float _targetYaw;
    private float _targetPitch;
    private float _targetRoll;
    private float _currentFov = 60f;
    private float _targetFov = 60f;

    // A -> B pan state
    private bool _hasPointA;
    private bool _hasPointB;
    private CameraPose _pointA;
    private CameraPose _pointB;

    // Waypoint rail state
    private readonly List<CameraPose> _waypoints = new List<CameraPose>();

    // Preset pan state
    private CameraPose _presetStartPose;
    private CameraPose _presetEndPose;

    // Playback timing
    private float _delayRemaining;
    private float _elapsed;
    private float _normalizedProgress;

    // Orbit runtime state
    private float _orbitAngleDeg;
    private Vector3 _resolvedOrbitPivot;

    public bool IsOverrideActive => _isOverrideActive;
    public bool FreeCamEnabled => _freeCamEnabled;
    public bool IsRightMouseLooking => _isRightMouseLooking;
    public MotionMode ActiveMotion => _activeMotion;
    public bool IsMotionPlaying => _activeMotion != MotionMode.None && !_isMotionPaused;
    public bool IsMotionPaused => _activeMotion != MotionMode.None && _isMotionPaused;
    public float DelayRemaining => _delayRemaining;
    public float NormalizedProgress => _normalizedProgress;

    public bool HasPointA => _hasPointA;
    public bool HasPointB => _hasPointB;
    public CameraPose PointA => _pointA;
    public CameraPose PointB => _pointB;
    public IReadOnlyList<CameraPose> Waypoints => _waypoints;

    public Camera TargetCamera
    {
        get
        {
            ResolveReferences();
            return _camera;
        }
    }

    public float CurrentFov => _isOverrideActive ? _targetFov : (TargetCamera != null ? TargetCamera.fieldOfView : 60f);
    public float CurrentRoll => _isOverrideActive ? _targetRoll : 0f;

    public void BindSceneReferences(RoundStateManager roundManager)
    {
        _roundManager = roundManager;
        _cameraPan = roundManager != null ? roundManager.cameraPanToLocation : null;
        _cameraFollow = roundManager != null ? roundManager.cameraFollowScript : null;
        _camera = _cameraPan != null && _cameraPan.mainCamera != null ? _cameraPan.mainCamera : Camera.main;
    }

    public void OnSceneChanged()
    {
        _isOverrideActive = false;
        _freeCamEnabled = false;
        _isRightMouseLooking = false;
        _activeMotion = MotionMode.None;
        _isMotionPaused = false;
        _hasSavedGamePose = false;
        _camera = null;
        _roundManager = null;
        _cameraPan = null;
        _cameraFollow = null;
    }

    private void ResolveReferences()
    {
        if (_roundManager == null)
            _roundManager = FindFirstObjectByType<RoundStateManager>();
        if (_cameraPan == null && _roundManager != null)
            _cameraPan = _roundManager.cameraPanToLocation;
        if (_cameraPan == null)
            _cameraPan = FindFirstObjectByType<CameraPanToLocation>();
        if (_cameraFollow == null && _roundManager != null)
            _cameraFollow = _roundManager.cameraFollowScript;
        if (_cameraFollow == null)
            _cameraFollow = FindFirstObjectByType<CameraFollowBallScript>();

        if (_camera == null)
        {
            if (_cameraPan != null && _cameraPan.mainCamera != null)
                _camera = _cameraPan.mainCamera;
            else
                _camera = Camera.main;
        }
    }

    public bool TakeCameraControl()
    {
        ResolveReferences();
        if (_camera == null) return false;

        if (!_isOverrideActive)
        {
            _savedGamePose = CameraPose.Capture(_camera, "Game Camera");
            _hasSavedGamePose = true;
            SyncRigFromCamera(_camera);
            _isOverrideActive = true;
        }

        _cameraPan?.CancelActiveMove();
        _cameraFollow?.StopTracking();
        return true;
    }

    public void ReleaseCameraControl(bool restoreSavedPose = false, bool moveToCurrentStateCamera = true)
    {
        _activeMotion = MotionMode.None;
        _isMotionPaused = false;
        _freeCamEnabled = false;
        _isRightMouseLooking = false;

        ResolveReferences();

        if (_isOverrideActive && _camera != null && _hasSavedGamePose)
        {
            _camera.fieldOfView = _savedGamePose.fieldOfView;
            if (restoreSavedPose)
            {
                _camera.transform.SetPositionAndRotation(_savedGamePose.position, _savedGamePose.rotation);
            }
        }

        _isOverrideActive = false;
        _hasSavedGamePose = false;

        if (!restoreSavedPose && moveToCurrentStateCamera)
        {
            MoveCameraToCurrentGameState();
        }
    }

    public bool MoveCameraToCurrentGameState()
    {
        ResolveReferences();
        if (_roundManager == null) return false;

        RoundBaseState state = _roundManager.currentState;
        if (state == null) return false;

        if (state == _roundManager.throwingBallState)
        {
            if (_roundManager.ballController != null && _roundManager.ballController.IsLaunched)
            {
                _roundManager.StartBallCameraTracking();
                return true;
            }
            _roundManager.MoveCamera(CameraLocation.BallThrowingCameraLocation);
            return true;
        }

        if (TryGetCameraLocationForState(state, out CameraLocation location))
        {
            _roundManager.MoveCamera(location);
            return true;
        }

        return false;
    }

    private bool TryGetCameraLocationForState(RoundBaseState state, out CameraLocation location)
    {
        if (state == _roundManager.mainMenuState)
        {
            location = CameraLocation.MainMenuCameraLocation;
            return true;
        }
        if (state == _roundManager.pinPlacementState || state == _roundManager.roundStartState)
        {
            location = CameraLocation.PinCameraLocation;
            return true;
        }
        if (state == _roundManager.shopState || state == _roundManager.roundWinState)
        {
            if (_roundManager.shopUI != null && _roundManager.shopUI.IsHexGridExpansionActive)
            {
                location = CameraLocation.PinCameraLocation;
            }
            else
            {
                location = CameraLocation.ShopCameraLocation;
            }
            return true;
        }
        if (state == _roundManager.spawnBossObjectsState)
        {
            location = CameraLocation.SpawnBossObjectsCameraPosition;
            return true;
        }
        if (state == _roundManager.scoringState || state == _roundManager.roundOverState)
        {
            location = CameraLocation.ScoringCameraLocation;
            return true;
        }
        if (_roundManager.IsLeaderboardActive)
        {
            location = CameraLocation.LeaderboardCameraLocation;
            return true;
        }

        location = CameraLocation.PinCameraLocation;
        return false;
    }

    public void SetFreeCamEnabled(bool enabled)
    {
        if (enabled)
        {
            if (!TakeCameraControl()) return;
            StopMotion();
            _freeCamEnabled = true;
        }
        else
        {
            _freeCamEnabled = false;
            _isRightMouseLooking = false;
        }
    }

    public void SetFov(float fov)
    {
        float clamped = Mathf.Clamp(fov, 15f, 110f);
        if (!TakeCameraControl()) return;
        _targetFov = clamped;
        _currentFov = clamped;
        if (_camera != null) _camera.fieldOfView = clamped;
    }

    public void ResetFov()
    {
        float defaultFov = _hasSavedGamePose ? _savedGamePose.fieldOfView : 60f;
        SetFov(defaultFov);
    }

    public void SetRoll(float rollDegrees)
    {
        if (!TakeCameraControl()) return;
        _targetRoll = Mathf.Clamp(rollDegrees, -45f, 45f);
        _currentRoll = _targetRoll;
    }

    public void SnapPose(CameraPose pose)
    {
        if (!TakeCameraControl()) return;
        StopMotion();
        ApplyImmediatePose(pose);
    }

    public void SetPointAFromCurrent()
    {
        ResolveReferences();
        if (_camera == null) return;
        _pointA = CameraPose.Capture(_camera, "Start (A)");
        _hasPointA = true;
    }

    public void SetPointBFromCurrent()
    {
        ResolveReferences();
        if (_camera == null) return;
        _pointB = CameraPose.Capture(_camera, "End (B)");
        _hasPointB = true;
    }

    public void JumpToA()
    {
        if (_hasPointA) SnapPose(_pointA);
    }

    public void JumpToB()
    {
        if (_hasPointB) SnapPose(_pointB);
    }

    public void SwapAB()
    {
        if (!_hasPointA || !_hasPointB) return;
        CameraPose temp = _pointA;
        _pointA = _pointB;
        _pointB = temp;
        _pointA.label = "Start (A)";
        _pointB.label = "End (B)";
    }

    public bool PlayABPan()
    {
        if (!_hasPointA || !_hasPointB) return false;
        if (!TakeCameraControl()) return false;

        _freeCamEnabled = false;
        _isRightMouseLooking = false;
        _activeMotion = MotionMode.ABPan;
        _isMotionPaused = false;
        _elapsed = 0f;
        _normalizedProgress = 0f;
        _delayRemaining = Mathf.Max(0f, panStartDelay);
        ApplyImmediatePose(_pointA);
        return true;
    }

    public void AddWaypointFromCurrent()
    {
        ResolveReferences();
        if (_camera == null) return;
        _waypoints.Add(CameraPose.Capture(_camera, $"Shot {_waypoints.Count + 1}"));
    }

    public void UpdateWaypointFromCurrent(int index)
    {
        ResolveReferences();
        if (_camera == null || index < 0 || index >= _waypoints.Count) return;
        string existingLabel = _waypoints[index].label;
        _waypoints[index] = CameraPose.Capture(_camera, existingLabel);
    }

    public void RemoveWaypoint(int index)
    {
        if (index < 0 || index >= _waypoints.Count) return;
        _waypoints.RemoveAt(index);
        if (_activeMotion == MotionMode.WaypointRail && _waypoints.Count < 2)
            StopMotion();
    }

    public void MoveWaypoint(int index, int delta)
    {
        int target = index + delta;
        if (index < 0 || index >= _waypoints.Count || target < 0 || target >= _waypoints.Count) return;
        CameraPose temp = _waypoints[index];
        _waypoints[index] = _waypoints[target];
        _waypoints[target] = temp;
    }

    public void ClearWaypoints()
    {
        _waypoints.Clear();
        if (_activeMotion == MotionMode.WaypointRail) StopMotion();
    }

    public void JumpToWaypoint(int index)
    {
        if (index < 0 || index >= _waypoints.Count) return;
        SnapPose(_waypoints[index]);
    }

    public bool PlayWaypointRail()
    {
        if (_waypoints.Count < 2) return false;
        if (!TakeCameraControl()) return false;

        _freeCamEnabled = false;
        _isRightMouseLooking = false;
        _activeMotion = MotionMode.WaypointRail;
        _isMotionPaused = false;
        _elapsed = 0f;
        _normalizedProgress = 0f;
        _delayRemaining = Mathf.Max(0f, panStartDelay);
        ApplyImmediatePose(_waypoints[0]);
        return true;
    }

    public bool PanToGameLocation(CameraLocation location)
    {
        ResolveReferences();
        if (_camera == null || _cameraPan == null) return false;
        if (!_cameraPan.TryGetCameraTarget(location, out Transform target) || target == null) return false;
        if (!TakeCameraControl()) return false;

        _freeCamEnabled = false;
        _isRightMouseLooking = false;
        _presetStartPose = CameraPose.Capture(_camera, "Current");
        _presetEndPose = new CameraPose
        {
            position = target.position,
            rotation = target.rotation,
            fieldOfView = _hasSavedGamePose ? _savedGamePose.fieldOfView : _camera.fieldOfView,
            label = location.ToString()
        };

        _activeMotion = MotionMode.PresetPan;
        _isMotionPaused = false;
        _elapsed = 0f;
        _normalizedProgress = 0f;
        _delayRemaining = Mathf.Max(0f, panStartDelay);
        return true;
    }

    public void SnapToGameLocation(CameraLocation location)
    {
        ResolveReferences();
        if (_cameraPan == null || !_cameraPan.TryGetCameraTarget(location, out Transform target) || target == null) return;
        SnapPose(new CameraPose
        {
            position = target.position,
            rotation = target.rotation,
            fieldOfView = _hasSavedGamePose ? _savedGamePose.fieldOfView : (_camera != null ? _camera.fieldOfView : 60f),
            label = location.ToString()
        });
    }

    public bool StartOrbit()
    {
        if (!TakeCameraControl()) return false;

        _freeCamEnabled = false;
        _isRightMouseLooking = false;
        _resolvedOrbitPivot = ComputeOrbitPivot(captureNewLookAhead: true);

        Vector3 flatOffset = _currentPos - _resolvedOrbitPivot;
        flatOffset.y = 0f;
        if (flatOffset.sqrMagnitude > 0.01f)
        {
            _orbitAngleDeg = Mathf.Atan2(flatOffset.x, flatOffset.z) * Mathf.Rad2Deg;
        }
        else
        {
            _orbitAngleDeg = 0f;
        }

        _activeMotion = MotionMode.Orbit;
        _isMotionPaused = false;
        _delayRemaining = Mathf.Max(0f, panStartDelay);
        return true;
    }

    public void SetCustomOrbitPivotFromCameraForward(float distance = 12f)
    {
        ResolveReferences();
        if (_camera == null) return;

        Ray ray = new Ray(_camera.transform.position, _camera.transform.forward);
        if (Physics.Raycast(ray, out RaycastHit hit, 120f))
        {
            customOrbitPivot = hit.point;
        }
        else
        {
            customOrbitPivot = _camera.transform.position + _camera.transform.forward * Mathf.Max(2f, distance);
        }

        orbitTargetMode = OrbitTargetMode.CustomPoint;
    }

    public void TogglePauseMotion()
    {
        if (_activeMotion == MotionMode.None) return;
        _isMotionPaused = !_isMotionPaused;
    }

    public void StopMotion()
    {
        _activeMotion = MotionMode.None;
        _isMotionPaused = false;
        _delayRemaining = 0f;
        if (_isOverrideActive && _camera != null)
        {
            SyncRigFromCamera(_camera);
        }
    }

    public void ScrubTo(float normalizedT)
    {
        float t = Mathf.Clamp01(normalizedT);
        _normalizedProgress = t;

        if (_activeMotion == MotionMode.ABPan && _hasPointA && _hasPointB)
        {
            _elapsed = t * Mathf.Max(0.1f, panDuration);
            EvaluateABPan(t);
        }
        else if (_activeMotion == MotionMode.WaypointRail && _waypoints.Count >= 2)
        {
            _elapsed = t * Mathf.Max(0.1f, panDuration);
            EvaluateWaypointRail(t);
        }
        else if (_activeMotion == MotionMode.PresetPan)
        {
            _elapsed = t * Mathf.Max(0.1f, panDuration);
            EvaluatePosePair(_presetStartPose, _presetEndPose, t);
        }
        else if (_hasPointA && _hasPointB && TakeCameraControl())
        {
            _activeMotion = MotionMode.ABPan;
            _isMotionPaused = true;
            _elapsed = t * Mathf.Max(0.1f, panDuration);
            EvaluateABPan(t);
        }
    }

    public void ProcessInput(bool pointerOverCheatMenu)
    {
        if (!_isOverrideActive || _camera == null) return;

        bool canReadMouse = !pointerOverCheatMenu || _isRightMouseLooking;
        bool rightMouseHeld = Input.GetMouseButton(1);

        if (canReadMouse && Input.GetMouseButtonDown(1))
        {
            // Right-drag works when Free-Cam is on, or even when idle in Camera Override mode for fast framing.
            if (_freeCamEnabled || _activeMotion == MotionMode.None)
            {
                _isRightMouseLooking = true;
            }
        }
        else if (!rightMouseHeld)
        {
            _isRightMouseLooking = false;
        }

        float dt = GetDeltaTime();
        if (dt <= 0f) return;

        bool freeMovementActive = _freeCamEnabled || _isRightMouseLooking;
        if (!freeMovementActive || _activeMotion != MotionMode.None) return;

        if (_isRightMouseLooking)
        {
            float mouseX = Input.GetAxisRaw("Mouse X") * freeCamLookSensitivity;
            float mouseY = Input.GetAxisRaw("Mouse Y") * freeCamLookSensitivity;
            _targetYaw += mouseX;
            _targetPitch = Mathf.Clamp(_targetPitch - mouseY, -89f, 89f);
        }

        // Keyboard translation works whenever Free-Cam is toggled on (even without holding RMB) or while holding RMB.
        if (!pointerOverCheatMenu || _isRightMouseLooking)
        {
            float moveX = 0f;
            float moveZ = 0f;
            float moveY = 0f;

            if (Input.GetKey(KeyCode.D) || Input.GetKey(KeyCode.RightArrow)) moveX += 1f;
            if (Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.LeftArrow)) moveX -= 1f;
            if (Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.UpArrow)) moveZ += 1f;
            if (Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.DownArrow)) moveZ -= 1f;
            if (Input.GetKey(KeyCode.E) || Input.GetKey(KeyCode.Space)) moveY += 1f;
            if (Input.GetKey(KeyCode.Q) || Input.GetKey(KeyCode.C)) moveY -= 1f;

            float speed = freeCamMoveSpeed;
            if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))
                speed *= freeCamFastMultiplier;
            else if (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl) || Input.GetKey(KeyCode.LeftAlt))
                speed *= freeCamSlowMultiplier;

            Quaternion lookRot = Quaternion.Euler(_targetPitch, _targetYaw, 0f);
            Vector3 forward = lookRot * Vector3.forward;
            Vector3 right = lookRot * Vector3.right;
            Vector3 displacement = (forward * moveZ + right * moveX + Vector3.up * moveY);
            if (displacement.sqrMagnitude > 1f) displacement.Normalize();
            _targetPos += displacement * (speed * dt);

            if (Input.GetKey(KeyCode.Z)) _targetRoll = Mathf.Clamp(_targetRoll + freeCamRollSpeed * dt, -45f, 45f);
            if (Input.GetKey(KeyCode.X)) _targetRoll = Mathf.Clamp(_targetRoll - freeCamRollSpeed * dt, -45f, 45f);

            float scroll = Input.mouseScrollDelta.y;
            if (Mathf.Abs(scroll) > 0.001f)
            {
                _targetFov = Mathf.Clamp(_targetFov - scroll * scrollFovSpeed * 0.25f, 15f, 110f);
            }
        }
    }

    private void LateUpdate()
    {
        if (!_isOverrideActive) return;

        ResolveReferences();
        if (_camera == null)
        {
            _isOverrideActive = false;
            return;
        }

        float dt = GetDeltaTime();

        if (_activeMotion != MotionMode.None)
        {
            if (!_isMotionPaused)
            {
                if (_delayRemaining > 0f)
                {
                    _delayRemaining = Mathf.Max(0f, _delayRemaining - Time.unscaledDeltaTime);
                }
                else
                {
                    AdvanceActiveMotion(dt);
                }
            }
        }
        else
        {
            float damp = freeCamSmoothness <= 0.01f ? 1f : 1f - Mathf.Exp(-freeCamSmoothness * dt);
            _currentPos = Vector3.Lerp(_currentPos, _targetPos, damp);
            _currentYaw = Mathf.LerpAngle(_currentYaw, _targetYaw, damp);
            _currentPitch = Mathf.Lerp(_currentPitch, _targetPitch, damp);
            _currentRoll = Mathf.Lerp(_currentRoll, _targetRoll, damp);
            _currentFov = Mathf.Lerp(_currentFov, _targetFov, damp);

            _camera.transform.SetPositionAndRotation(_currentPos, Quaternion.Euler(_currentPitch, _currentYaw, _currentRoll));
            _camera.fieldOfView = _currentFov;
        }
    }

    private void AdvanceActiveMotion(float dt)
    {
        if (_activeMotion == MotionMode.Orbit)
        {
            _orbitAngleDeg += orbitSpeedDegPerSec * dt;
            Vector3 pivot = ComputeOrbitPivot(captureNewLookAhead: false);
            float rad = _orbitAngleDeg * Mathf.Deg2Rad;
            Vector3 offset = new Vector3(Mathf.Sin(rad) * orbitRadius, orbitHeightOffset, Mathf.Cos(rad) * orbitRadius);
            Vector3 desiredPos = pivot + offset;
            Vector3 lookTarget = pivot + Vector3.up * orbitLookAtYOffset;
            Quaternion desiredRot = Quaternion.LookRotation((lookTarget - desiredPos).normalized, Vector3.up) *
                Quaternion.Euler(0f, 0f, _targetRoll);

            float damp = freeCamSmoothness <= 0.01f ? 1f : 1f - Mathf.Exp(-Mathf.Max(6f, freeCamSmoothness) * dt);
            _currentPos = Vector3.Lerp(_currentPos, desiredPos, damp);
            _currentFov = Mathf.Lerp(_currentFov, _targetFov, damp);
            Quaternion smoothedRot = Quaternion.Slerp(_camera.transform.rotation, desiredRot, damp);
            _camera.transform.SetPositionAndRotation(_currentPos, smoothedRot);
            _camera.fieldOfView = _currentFov;
            SyncTargetAnglesFromQuaternion(smoothedRot);
            return;
        }

        float duration = Mathf.Max(0.1f, panDuration);
        _elapsed += dt;

        bool finished = false;
        float t;

        switch (panLoopMode)
        {
            case PanLoopMode.Loop:
                t = (_elapsed % duration) / duration;
                break;
            case PanLoopMode.PingPong:
                t = Mathf.PingPong(_elapsed / duration, 1f);
                break;
            default:
                if (_elapsed >= duration)
                {
                    t = 1f;
                    finished = true;
                }
                else
                {
                    t = _elapsed / duration;
                }
                break;
        }

        _normalizedProgress = t;

        switch (_activeMotion)
        {
            case MotionMode.ABPan:
                EvaluateABPan(t);
                break;
            case MotionMode.WaypointRail:
                EvaluateWaypointRail(t);
                break;
            case MotionMode.PresetPan:
                EvaluatePosePair(_presetStartPose, _presetEndPose, t);
                break;
        }

        if (finished)
        {
            _activeMotion = MotionMode.None;
            _isMotionPaused = false;
            SyncRigFromCamera(_camera);
        }
    }

    private void EvaluateABPan(float rawT)
    {
        if (!_hasPointA || !_hasPointB) return;
        EvaluatePosePair(_pointA, _pointB, rawT);
    }

    private void EvaluatePosePair(CameraPose from, CameraPose to, float rawT)
    {
        float eased = EvaluateEasing(rawT, panEasing);
        Vector3 pos = Vector3.LerpUnclamped(from.position, to.position, eased);
        Quaternion rot = Quaternion.SlerpUnclamped(from.rotation, to.rotation, eased);
        float fov = Mathf.LerpUnclamped(from.fieldOfView, to.fieldOfView, eased);

        ApplyImmediatePose(new CameraPose
        {
            position = pos,
            rotation = rot,
            fieldOfView = fov
        });
    }

    private void EvaluateWaypointRail(float rawT)
    {
        int count = _waypoints.Count;
        if (count < 2) return;

        float eased = EvaluateEasing(rawT, panEasing);
        float scaled = Mathf.Clamp01(eased) * (count - 1);
        int segIndex = Mathf.Min(Mathf.FloorToInt(scaled), count - 2);
        float localT = scaled - segIndex;

        CameraPose p0 = _waypoints[Mathf.Max(0, segIndex - 1)];
        CameraPose p1 = _waypoints[segIndex];
        CameraPose p2 = _waypoints[segIndex + 1];
        CameraPose p3 = _waypoints[Mathf.Min(count - 1, segIndex + 2)];

        Vector3 pos = CatmullRom(p0.position, p1.position, p2.position, p3.position, localT);
        Quaternion rot = Quaternion.Slerp(p1.rotation, p2.rotation, SmoothLocalT(localT));
        float fov = Mathf.Lerp(p1.fieldOfView, p2.fieldOfView, localT);

        ApplyImmediatePose(new CameraPose
        {
            position = pos,
            rotation = rot,
            fieldOfView = fov
        });
    }

    private static Vector3 CatmullRom(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
    {
        float t2 = t * t;
        float t3 = t2 * t;
        return 0.5f * (
            (2f * p1) +
            (-p0 + p2) * t +
            (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 +
            (-p0 + 3f * p1 - 3f * p2 + p3) * t3
        );
    }

    private static float SmoothLocalT(float t) => t * t * (3f - 2f * t);

    private static float EvaluateEasing(float t, PanEasing easing)
    {
        t = Mathf.Clamp01(t);
        switch (easing)
        {
            case PanEasing.SmoothStep:
                return t * t * (3f - 2f * t);
            case PanEasing.EaseInOutCubic:
                return t < 0.5f ? 4f * t * t * t : 1f - Mathf.Pow(-2f * t + 2f, 3f) * 0.5f;
            case PanEasing.EaseOutCubic:
                float inv = 1f - t;
                return 1f - inv * inv * inv;
            case PanEasing.EaseInCubic:
                return t * t * t;
            default:
                return t;
        }
    }

    private Vector3 ComputeOrbitPivot(bool captureNewLookAhead)
    {
        ResolveReferences();

        switch (orbitTargetMode)
        {
            case OrbitTargetMode.PinsCenter:
                if (_roundManager != null && _roundManager.allActivePinsInTheFrame != null && _roundManager.allActivePinsInTheFrame.Length > 0)
                {
                    Vector3 sum = Vector3.zero;
                    int count = 0;
                    foreach (PinBase pin in _roundManager.allActivePinsInTheFrame)
                    {
                        if (pin == null) continue;
                        sum += pin.transform.position;
                        count++;
                    }
                    if (count > 0) return sum / count;
                }
                if (_roundManager != null && _roundManager.gridManager != null && _roundManager.gridManager.grid != null)
                {
                    return _roundManager.gridManager.grid.transform.position;
                }
                return Vector3.zero;

            case OrbitTargetMode.BowlingBall:
                if (_roundManager != null && _roundManager.ballController != null)
                    return _roundManager.ballController.transform.position;
                GameObject ballObj = GameObject.FindGameObjectWithTag("Ball");
                if (ballObj != null) return ballObj.transform.position;
                return Vector3.zero;

            case OrbitTargetMode.LookAheadPoint:
                if (captureNewLookAhead && _camera != null)
                {
                    _resolvedOrbitPivot = _camera.transform.position + _camera.transform.forward * Mathf.Max(2f, orbitRadius);
                }
                return _resolvedOrbitPivot;

            default:
                return customOrbitPivot;
        }
    }

    private void ApplyImmediatePose(CameraPose pose)
    {
        _currentPos = pose.position;
        _targetPos = pose.position;
        _currentFov = Mathf.Clamp(pose.fieldOfView, 15f, 110f);
        _targetFov = _currentFov;

        SyncTargetAnglesFromQuaternion(pose.rotation);
        _currentYaw = _targetYaw;
        _currentPitch = _targetPitch;
        _currentRoll = _targetRoll;

        if (_camera != null)
        {
            _camera.transform.SetPositionAndRotation(pose.position, pose.rotation);
            _camera.fieldOfView = _currentFov;
        }
    }

    private void SyncRigFromCamera(Camera cam)
    {
        if (cam == null) return;
        _currentPos = cam.transform.position;
        _targetPos = _currentPos;
        _currentFov = cam.fieldOfView;
        _targetFov = _currentFov;
        SyncTargetAnglesFromQuaternion(cam.transform.rotation);
        _currentYaw = _targetYaw;
        _currentPitch = _targetPitch;
        _currentRoll = _targetRoll;
    }

    private void SyncTargetAnglesFromQuaternion(Quaternion q)
    {
        Vector3 euler = q.eulerAngles;
        _targetPitch = NormalizeAngle(euler.x);
        _targetYaw = NormalizeAngle(euler.y);
        _targetRoll = NormalizeAngle(euler.z);
    }

    private static float NormalizeAngle(float angle)
    {
        angle %= 360f;
        if (angle > 180f) angle -= 360f;
        if (angle < -180f) angle += 360f;
        return angle;
    }

    private float GetDeltaTime()
    {
        return useUnscaledTime ? Time.unscaledDeltaTime : Time.deltaTime;
    }
}
