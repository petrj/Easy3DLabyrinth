#if ANDROID
using System;
using System.Diagnostics;
using Android.App;
using Android.Content.PM;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Opengl;
using Android.OS;
using Android.Runtime;
using Android.Util;
using Android.Views;
using Android.Widget;
using Java.Nio;
using AndroidActivity = Android.App.Activity;
using KhronosEglConfig = Javax.Microedition.Khronos.Egl.EGLConfig;
using KhronosGL10 = Javax.Microedition.Khronos.Opengles.IGL10;

namespace MauiSilkOpenGL.Platforms.Android;

[Activity(
    Label = "Easy 3D Labyrinth",
    Theme = "@android:style/Theme.DeviceDefault.NoActionBar",
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation,
    ScreenOrientation = ScreenOrientation.Unspecified)]
public class OpenGlActivity : AndroidActivity
{
    private readonly LabyrinthGame _game = new();
    private readonly SpaceDemoModel _space = new();
    private readonly LaboratoryModel _laboratory = new();
    private readonly LabyrinthSoundPlayer _soundPlayer = new();
    private GameSceneMode _sceneMode;
    private GraphicsQuality _graphicsQuality = GraphicsQualitySettings.DefaultQuality;
    private GLSurfaceView? _glSurfaceView;
    private LinearLayout? _headerLayout;
    private TextView? _objectiveLabel;
    private global::Android.Widget.Button? _zoomOutButton;
    private global::Android.Widget.Button? _zoomInButton;
    private global::Android.Widget.Button? _runButton;
    private global::Android.Widget.Button? _crouchButton;
    private global::Android.Widget.Button? _officeKeypadButton;
    private AlertDialog? _officeKeypadDialog;
    private FrameLayout? _loadingOverlay;
    private global::Android.Widget.ProgressBar? _loadingProgressBar;
    private TextView? _loadingStatusLabel;
    private TextView? _loadingPercentLabel;
    private LaboratoryGlesRenderer? _laboratoryRenderer;
    private CancellationTokenSource? _laboratoryLoadCts;
    private bool _lastZoomCanIn;
    private bool _lastZoomCanOut;
    private bool _lastZoomActive;
    private bool _lastIsRunning;
    private bool _lastIsCrouching;
    private Handler? _controlHandler;
    private Java.Lang.Runnable? _controlTick;
    private readonly Stopwatch _controlClock = Stopwatch.StartNew();
    private double _lastControlTime;
    private MultiTouchControlsView? _multiTouchControls;
    private TouchControlAction _activeControls = TouchControlAction.None;
    private TouchControlAction _keyControls = TouchControlAction.None;
    private TouchControlAction _hatControls = TouchControlAction.None;
    private float _stickMove;
    private float _stickTurn;
    private float _stickStrafe;
    private readonly Dictionary<TouchControlAction, global::Android.Widget.Button> _controlButtons = new();
    private readonly Dictionary<int, TouchControlAction> _leftPointerActions = new();
    private readonly Dictionary<int, TouchControlAction> _rightPointerActions = new();
    private readonly HashSet<Keycode> _heldKeys = new();
    private int _lastLevel = -1;
    private int _lastCollected = -1;
    private bool _lastExitUnlocked;
    private float _lastTouchX;
    private float _lastTouchY;
    private float _lastPinchDistance;
    private bool _isPinching;

    [Flags]
    private enum TouchControlAction
    {
        None = 0,
        Forward = 1,
        Backward = 2,
        Left = 4,
        Right = 8,
        StrafeLeft = 16,
        StrafeRight = 32,
        LookUp = 64,
        LookDown = 128
    }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        LocalizationManager.Initialize();
        RequestWindowFeature(WindowFeatures.NoTitle);
        ActionBar?.Hide();
        _game.SoundRequested += _soundPlayer.Play;
        _soundPlayer.PlaybackFinished += _game.NotifySoundPlaybackFinished;
        var requestedMode = Intent?.GetIntExtra("sceneMode", (int)GameSceneMode.Labyrinth) ?? (int)GameSceneMode.Labyrinth;
        _sceneMode = Enum.IsDefined(typeof(GameSceneMode), requestedMode) ? (GameSceneMode)requestedMode : GameSceneMode.Labyrinth;
        var requestedQuality = Intent?.GetIntExtra("graphicsQuality", (int)GraphicsQualitySettings.DefaultQuality) ?? (int)GraphicsQualitySettings.DefaultQuality;
        _graphicsQuality = Enum.IsDefined(typeof(GraphicsQuality), requestedQuality)
            ? (GraphicsQuality)requestedQuality
            : GraphicsQualitySettings.DefaultQuality;
        _game.LevelCompleted += OnLevelCompleted;
        if (_sceneMode == GameSceneMode.Labyrinth)
        {
            _game.StartAtLevel(Intent?.GetIntExtra("startLevel", 1) ?? 1);
        }

        _glSurfaceView = new GLSurfaceView(this)
        {
            Focusable = true,
            FocusableInTouchMode = true,
            PreserveEGLContextOnPause = true
        };
        _glSurfaceView.SetEGLContextClientVersion(2);
        if (_sceneMode == GameSceneMode.Laboratory)
        {
            _laboratoryRenderer = new LaboratoryGlesRenderer(
                _laboratory,
                ReportLaboratoryLoadingProgress,
                OnLaboratorySceneReady,
                _graphicsQuality);
            _glSurfaceView.SetRenderer(_laboratoryRenderer);
        }
        else
        {
            _glSurfaceView.SetRenderer(_sceneMode == GameSceneMode.SpaceDemo
                ? new SpaceDemoGlesRenderer(_space)
                : new LabyrinthGlesRenderer(_game));
        }
        _glSurfaceView.RenderMode = Rendermode.Continuously;
        _glSurfaceView.Touch += OnSurfaceTouch;
        _glSurfaceView.RequestFocus();

        var rootLayout = new FrameLayout(this);
        rootLayout.AddView(_glSurfaceView, new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.MatchParent));
        var legacyShowOnScreenControls = Intent?.GetBooleanExtra("showOnScreenControls", true) ?? true;
        var requestedTouchControlMode = Intent?.GetIntExtra(
            "touchControlMode",
            legacyShowOnScreenControls ? (int)TouchControlMode.Buttons : (int)TouchControlMode.None)
            ?? (int)TouchControlMode.Buttons;
        var touchControlMode = Enum.IsDefined(typeof(TouchControlMode), requestedTouchControlMode)
            ? (TouchControlMode)requestedTouchControlMode
            : TouchControlMode.Buttons;

        // Compact header overlay (objective on left, compact close button on right)
        var basePadH = Dp(12);
        var basePadV = Dp(6);
        _headerLayout = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal
        };
        _headerLayout.SetGravity(GravityFlags.CenterVertical);
        _headerLayout.SetPadding(basePadH, basePadV, basePadH, basePadV);
        _headerLayout.SetBackgroundColor(global::Android.Graphics.Color.Argb(165, 15, 23, 42));

        var textColumn = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical
        };

        if (_sceneMode != GameSceneMode.Labyrinth)
        {
            var titleLabel = new TextView(this)
            {
                Text = _sceneMode == GameSceneMode.SpaceDemo
                    ? LocalizationManager.GetString("StartSpaceDemo")
                    : "Laboratory (debug)",
                TextSize = 15,
                Typeface = Typeface.DefaultBold
            };
            titleLabel.SetSingleLine(true);
            titleLabel.SetTextColor(global::Android.Graphics.Color.White);
            textColumn.AddView(titleLabel);
        }

        _objectiveLabel = new TextView(this)
        {
            TextSize = _sceneMode != GameSceneMode.Labyrinth ? 12 : 14,
            Typeface = _sceneMode != GameSceneMode.Labyrinth ? Typeface.Default : Typeface.DefaultBold
        };
        _objectiveLabel.SetSingleLine(true);
        _objectiveLabel.SetTextColor(global::Android.Graphics.Color.Rgb(203, 213, 225));
        textColumn.AddView(_objectiveLabel);
        UpdateObjective();

        var textColumnParams = new LinearLayout.LayoutParams(
            0,
            ViewGroup.LayoutParams.WrapContent,
            1f)
        {
            RightMargin = Dp(10)
        };
        _headerLayout.AddView(textColumn, textColumnParams);

        if (_sceneMode == GameSceneMode.Laboratory)
        {
            _zoomOutButton = CreateLaboratoryHeaderZoomButton("-");
            _zoomOutButton.Click += (s, e) => StepLaboratoryZoomOut();
            _headerLayout.AddView(_zoomOutButton, new LinearLayout.LayoutParams(Dp(36), Dp(34))
            {
                RightMargin = Dp(6)
            });

            _zoomInButton = CreateLaboratoryHeaderZoomButton("+");
            _zoomInButton.Click += (s, e) => StepLaboratoryZoomIn();
            _headerLayout.AddView(_zoomInButton, new LinearLayout.LayoutParams(Dp(36), Dp(34))
            {
                RightMargin = Dp(6)
            });

            _runButton = new global::Android.Widget.Button(this)
            {
                Text = "Run",
                TextSize = 12,
                Background = CreateCrouchButtonBackground(crouching: false),
                Focusable = false,
                FocusableInTouchMode = false
            };
            _runButton.SetTextColor(global::Android.Graphics.Color.White);
            _runButton.SetAllCaps(false);
            _runButton.SetMinimumWidth(0);
            _runButton.SetMinimumHeight(0);
            _runButton.SetMinWidth(0);
            _runButton.SetMinHeight(0);
            _runButton.SetPadding(Dp(10), 0, Dp(10), 0);
            _runButton.Click += (s, e) => ToggleLaboratoryRun();
            _headerLayout.AddView(_runButton, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WrapContent,
                Dp(34))
            {
                RightMargin = Dp(6)
            });

            _crouchButton = new global::Android.Widget.Button(this)
            {
                Text = "Crouch",
                TextSize = 12,
                Background = CreateCrouchButtonBackground(crouching: false),
                Focusable = false,
                FocusableInTouchMode = false
            };
            _crouchButton.SetTextColor(global::Android.Graphics.Color.White);
            _crouchButton.SetAllCaps(false);
            _crouchButton.SetMinimumWidth(0);
            _crouchButton.SetMinimumHeight(0);
            _crouchButton.SetMinWidth(0);
            _crouchButton.SetMinHeight(0);
            _crouchButton.SetPadding(Dp(12), 0, Dp(12), 0);
            _crouchButton.Click += (s, e) => ToggleLaboratoryCrouch();

            var crouchParams = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WrapContent,
                Dp(34))
            {
                RightMargin = Dp(8)
            };
            _headerLayout.AddView(_crouchButton, crouchParams);
            UpdateLaboratoryZoomButtons(force: true);
            UpdateLaboratoryPoseButtons(force: true);
        }

        // Compact Close button
        var closeBackground = new GradientDrawable();
        closeBackground.SetShape(ShapeType.Rectangle);
        closeBackground.SetCornerRadius(Dp(10));
        closeBackground.SetColor(global::Android.Graphics.Color.Argb(220, 220, 38, 38));

        var closeButton = new global::Android.Widget.Button(this)
        {
            Text = $"✕ {LocalizationManager.GetString("Close")}",
            TextSize = 12,
            Background = closeBackground,
            Focusable = false,
            FocusableInTouchMode = false
        };
        closeButton.SetTextColor(global::Android.Graphics.Color.White);
        closeButton.SetAllCaps(false);
        closeButton.SetMinimumWidth(0);
        closeButton.SetMinimumHeight(0);
        closeButton.SetMinWidth(0);
        closeButton.SetMinHeight(0);
        closeButton.SetPadding(Dp(12), 0, Dp(12), 0);
        closeButton.Click += (s, e) => Finish();

        var btnParams = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent,
            Dp(34));
        _headerLayout.AddView(closeButton, btnParams);

        var headerParams = new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            Gravity = GravityFlags.Top
        };
        if ((_sceneMode is GameSceneMode.Labyrinth or GameSceneMode.Laboratory) && touchControlMode == TouchControlMode.MultiTouch)
            AddMultiTouchControls(rootLayout, basePadH, basePadV);
        else
            AddMovementControls(
                rootLayout,
                basePadH,
                basePadV,
                touchControlMode != TouchControlMode.None);

        if (_sceneMode == GameSceneMode.Laboratory)
        {
            AddLaboratoryOfficeKeypadButton(rootLayout);
            AddLaboratoryLoadingOverlay(rootLayout);
        }

        rootLayout.AddView(_headerLayout, headerParams);
        SetupControlLoop();

        SetContentView(rootLayout);

        if (_sceneMode == GameSceneMode.Laboratory)
            StartLaboratorySceneLoad();
    }

    private void AddMultiTouchControls(FrameLayout rootLayout, int headerBasePadH, int headerBasePadV)
    {
        _multiTouchControls = new MultiTouchControlsView(
            this,
            Dp(76),
            (move, strafe) =>
            {
                _stickMove = move;
                _stickStrafe = strafe;
            },
            deltaX =>
            {
                if (_sceneMode == GameSceneMode.Labyrinth)
                    _game.Rotate(-deltaX * 0.3f);
                else
                    _laboratory.Rotate(-deltaX * 0.3f);
            },
            deltaY =>
            {
                if (_sceneMode == GameSceneMode.Laboratory)
                    _laboratory.LookVertical(-deltaY * 0.3f);
            })
        {
            ContentDescription = LocalizationManager.GetString("TouchDescription")
        };

        rootLayout.AddView(
            _multiTouchControls,
            1,
            new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent,
                ViewGroup.LayoutParams.MatchParent));

        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            rootLayout.SetOnApplyWindowInsetsListener(new SafeAreaInsetsListener((left, top, right, bottom) =>
            {
                _headerLayout?.SetPadding(headerBasePadH + left, headerBasePadV + top, headerBasePadH + right, headerBasePadV);
                _multiTouchControls?.SetSafeInsets(left, bottom);
            }));
        }
    }

    private void OnSurfaceTouch(object? sender, global::Android.Views.View.TouchEventArgs e)
    {
        var motion = e.Event;
        if (_sceneMode == GameSceneMode.Laboratory)
        {
            if (motion == null)
                return;
            if (motion.Action == MotionEventActions.Down)
            {
                _lastTouchX = motion.GetX();
                _lastTouchY = motion.GetY();
            }
            else if (motion.Action == MotionEventActions.Move && motion.PointerCount == 1)
            {
                var x = motion.GetX();
                var y = motion.GetY();
                _laboratory.Rotate(-((x - _lastTouchX) * 0.3f));
                _laboratory.LookVertical(-((y - _lastTouchY) * 0.3f));
                _lastTouchX = x;
                _lastTouchY = y;
            }
            e.Handled = true;
            return;
        }

        if (_sceneMode == GameSceneMode.Labyrinth)
            return;
        if (motion == null)
            return;

        if (motion.Action == MotionEventActions.Down)
        {
            _lastTouchX = motion.GetX();
            _lastTouchY = motion.GetY();
            _isPinching = false;
        }
        else if (motion.Action == MotionEventActions.Pointer2Down)
        {
            _lastPinchDistance = GetTouchDistance(motion);
            _isPinching = true;
        }
        else if (motion.Action == MotionEventActions.Move)
        {
            if (motion.PointerCount > 1)
            {
                var distance = GetTouchDistance(motion);
                if (_lastPinchDistance > 0)
                {
                    var zoom = -((distance - _lastPinchDistance) * 0.025f);
                    _space.Zoom(zoom);
                }
                _lastPinchDistance = distance;
                _isPinching = true;
            }
            else if (!_isPinching)
            {
                var x = motion.GetX();
                var y = motion.GetY();
                var horizontal = (_lastTouchX - x) * 0.3f;
                var vertical = (y - _lastTouchY) * 0.3f;
                _space.Rotate(horizontal, vertical);
                _lastTouchX = x;
                _lastTouchY = y;
            }
        }
        else if (motion.Action == MotionEventActions.Up ||
                 motion.Action == MotionEventActions.Pointer1Up ||
                 motion.Action == MotionEventActions.Pointer2Up)
        {
            _isPinching = false;
            _lastPinchDistance = 0;
        }

        e.Handled = true;
    }

    private static float GetTouchDistance(MotionEvent motion)
    {
        var dx = motion.GetX(0) - motion.GetX(1);
        var dy = motion.GetY(0) - motion.GetY(1);
        return MathF.Sqrt(dx * dx + dy * dy);
    }

    private void AddMovementControls(
        FrameLayout rootLayout,
        int headerBasePadH,
        int headerBasePadV,
        bool showOnScreenControls)
    {
        var buttonSize = Dp(62);
        var gap = Dp(4);
        var sideMargin = Dp(14);
        var bottomMargin = Dp(14);

        // Left thumb cluster (bottom-left): Forward above Backward
        var leftCluster = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            Visibility = showOnScreenControls ? ViewStates.Visible : ViewStates.Gone
        };
        var forwardButton = CreateHoldButton("\u25B2", TouchControlAction.Forward);
        var backwardButton = CreateHoldButton("\u25BC", TouchControlAction.Backward);
        leftCluster.AddView(
            forwardButton,
            new LinearLayout.LayoutParams(buttonSize, buttonSize) { BottomMargin = gap });
        leftCluster.AddView(
            backwardButton,
            new LinearLayout.LayoutParams(buttonSize, buttonSize));
        AttachSlideTouchHandler(
            leftCluster,
            _leftPointerActions,
            (forwardButton, TouchControlAction.Forward),
            (backwardButton, TouchControlAction.Backward));

        var leftParams = new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent,
            ViewGroup.LayoutParams.WrapContent)
        {
            Gravity = GravityFlags.Bottom | GravityFlags.Left,
            LeftMargin = sideMargin,
            BottomMargin = bottomMargin
        };
        rootLayout.AddView(leftCluster, leftParams);

        // Right thumb cluster (bottom-right): Turn Left beside Turn Right
        var rightCluster = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            Visibility = showOnScreenControls ? ViewStates.Visible : ViewStates.Gone
        };
        var leftButton = CreateHoldButton("\u25C0", TouchControlAction.Left);
        var rightButton = CreateHoldButton("\u25B6", TouchControlAction.Right);
        rightCluster.AddView(
            leftButton,
            new LinearLayout.LayoutParams(buttonSize, buttonSize) { RightMargin = gap });
        rightCluster.AddView(
            rightButton,
            new LinearLayout.LayoutParams(buttonSize, buttonSize));
        AttachSlideTouchHandler(
            rightCluster,
            _rightPointerActions,
            (leftButton, TouchControlAction.Left),
            (rightButton, TouchControlAction.Right));

        var rightParams = new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent,
            ViewGroup.LayoutParams.WrapContent)
        {
            Gravity = GravityFlags.Bottom | GravityFlags.Right,
            RightMargin = sideMargin,
            BottomMargin = bottomMargin
        };
        rootLayout.AddView(rightCluster, rightParams);

        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            rootLayout.SetOnApplyWindowInsetsListener(new SafeAreaInsetsListener((left, top, right, bottom) =>
            {
                _headerLayout?.SetPadding(headerBasePadH + left, headerBasePadV + top, headerBasePadH + right, headerBasePadV);

                leftParams.LeftMargin = sideMargin + left;
                leftParams.BottomMargin = bottomMargin + bottom;
                leftCluster.LayoutParameters = leftParams;

                rightParams.RightMargin = sideMargin + right;
                rightParams.BottomMargin = bottomMargin + bottom;
                rightCluster.LayoutParameters = rightParams;
            }));
        }
    }

    private void AttachSlideTouchHandler(
        LinearLayout cluster,
        Dictionary<int, TouchControlAction> pointerActions,
        params (global::Android.Widget.Button Button, TouchControlAction Action)[] buttons)
    {
        var isVertical = cluster.Orientation == Orientation.Vertical;
        cluster.Touch += (_, e) =>
        {
            var motion = e.Event;
            if (motion == null)
                return;

            switch (motion.ActionMasked)
            {
                case MotionEventActions.Down:
                case MotionEventActions.PointerDown:
                {
                    var index = motion.ActionIndex;
                    var pointerId = motion.GetPointerId(index);
                    var hit = HitTestClusterButton(motion.GetX(index), motion.GetY(index), isVertical, buttons);
                    if (hit != TouchControlAction.None)
                        pointerActions[pointerId] = hit;
                    break;
                }
                case MotionEventActions.Move:
                {
                    for (var i = 0; i < motion.PointerCount; i++)
                    {
                        var pointerId = motion.GetPointerId(i);
                        var hit = HitTestClusterButton(motion.GetX(i), motion.GetY(i), isVertical, buttons);
                        if (hit != TouchControlAction.None)
                            pointerActions[pointerId] = hit;
                        else
                            pointerActions.Remove(pointerId);
                    }
                    break;
                }
                case MotionEventActions.Up:
                case MotionEventActions.PointerUp:
                {
                    var pointerId = motion.GetPointerId(motion.ActionIndex);
                    pointerActions.Remove(pointerId);
                    break;
                }
                case MotionEventActions.Cancel:
                {
                    pointerActions.Clear();
                    break;
                }
            }

            UpdateActiveControls();
            e.Handled = true;
        };
    }

    private static TouchControlAction HitTestClusterButton(
        float x,
        float y,
        bool isVertical,
        (global::Android.Widget.Button Button, TouchControlAction Action)[] buttons)
    {
        if (buttons.Length == 0)
            return TouchControlAction.None;

        var first = buttons[0].Button;
        var last = buttons[^1].Button;
        var boundsLeft = first.Left;
        var boundsTop = first.Top;
        var boundsRight = last.Right;
        var boundsBottom = last.Bottom;

        if (x < boundsLeft || x > boundsRight || y < boundsTop || y > boundsBottom)
            return TouchControlAction.None;

        // Assign coordinates (including the narrow gap between buttons) to the nearest button
        var bestAction = TouchControlAction.None;
        var bestDistance = float.MaxValue;
        foreach (var (button, action) in buttons)
        {
            var center = isVertical
                ? (button.Top + button.Bottom) * 0.5f
                : (button.Left + button.Right) * 0.5f;
            var distance = MathF.Abs((isVertical ? y : x) - center);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                bestAction = action;
            }
        }

        return bestAction;
    }

    private void UpdateActiveControls()
    {
        var next = TouchControlAction.None;
        foreach (var action in _leftPointerActions.Values)
            next |= action;
        foreach (var action in _rightPointerActions.Values)
            next |= action;

        var changed = next ^ _activeControls;
        _activeControls = next;
        if (changed == TouchControlAction.None)
            return;

        foreach (var (action, button) in _controlButtons)
        {
            if ((changed & action) != 0)
                button.Background = CreateButtonBackground(pressed: (next & action) != 0);
        }
    }

    private global::Android.Widget.Button CreateHoldButton(string label, TouchControlAction action)
    {
        var button = new global::Android.Widget.Button(this)
        {
            Text = label,
            TextSize = 24,
            Background = CreateButtonBackground(pressed: false),
            Clickable = false,
            Focusable = false
        };
        button.SetTextColor(global::Android.Graphics.Color.Argb(255, 207, 250, 254));
        button.SetPadding(0, 0, 0, 0);
        button.SetAllCaps(false);
        button.Typeface = Typeface.DefaultBold;
        button.SetShadowLayer(
            Dp(4),
            0,
            0,
            global::Android.Graphics.Color.Argb(150, 34, 211, 238));
        button.Elevation = Dp(6);

        _controlButtons[action] = button;
        return button;
    }

    private GradientDrawable CreateButtonBackground(bool pressed)
    {
        var drawable = new GradientDrawable();
        drawable.SetShape(ShapeType.Rectangle);
        drawable.SetCornerRadius(Dp(18));
        drawable.SetColor(pressed
            ? global::Android.Graphics.Color.Argb(225, 8, 95, 120)
            : global::Android.Graphics.Color.Argb(205, 7, 20, 34));
        drawable.SetStroke(
            Dp(2),
            pressed
                ? global::Android.Graphics.Color.Argb(245, 94, 234, 212)
                : global::Android.Graphics.Color.Argb(220, 34, 211, 238));
        return drawable;
    }

    private void SetupControlLoop()
    {
        _controlHandler = new Handler(Looper.MainLooper!);
        _controlTick = new Java.Lang.Runnable(() =>
        {
            ApplyActiveControls();
            _controlHandler?.PostDelayed(_controlTick!, 33);
        });
    }

    private void ApplyActiveControls()
    {
        var now = _controlClock.Elapsed.TotalSeconds;
        var dt = (float)Math.Clamp(now - _lastControlTime, 0.0, 0.1);
        _lastControlTime = now;

        if (dt <= 0f)
            return;

        var discrete = _activeControls | _keyControls | _hatControls;
        var moveInput = Math.Clamp(
            ((discrete & TouchControlAction.Forward) != 0 ? 1f : 0f) -
            ((discrete & TouchControlAction.Backward) != 0 ? 1f : 0f) +
            _stickMove, -1f, 1f);
        var turnInput = Math.Clamp(
            ((discrete & TouchControlAction.Right) != 0 ? 1f : 0f) -
            ((discrete & TouchControlAction.Left) != 0 ? 1f : 0f) +
            _stickTurn, -1f, 1f);
        var strafeInput = Math.Clamp(
            ((discrete & TouchControlAction.StrafeRight) != 0 ? 1f : 0f) -
            ((discrete & TouchControlAction.StrafeLeft) != 0 ? 1f : 0f) +
            _stickStrafe, -1f, 1f);
        var lookVerticalInput =
            ((discrete & TouchControlAction.LookUp) != 0 ? 1f : 0f) -
            ((discrete & TouchControlAction.LookDown) != 0 ? 1f : 0f);

        if (moveInput == 0f && turnInput == 0f && strafeInput == 0f && lookVerticalInput == 0f)
        {
            if (_sceneMode == GameSceneMode.Laboratory)
            {
                UpdateLaboratoryZoomButtons();
                UpdateLaboratoryOfficeKeypadButton();
            }
            return;
        }

        if (_sceneMode == GameSceneMode.SpaceDemo)
        {
            const float tiltSpeed = 55f;
            const float turnSpeed = 75f;
            const float zoomSpeed = 16f;
            if (moveInput != 0f || turnInput != 0f)
                _space.Rotate(turnSpeed * turnInput * dt, -tiltSpeed * moveInput * dt);
            if (strafeInput != 0f)
                _space.Zoom(zoomSpeed * strafeInput * dt);
            return;
        }

        const float moveSpeed = 1.15f;
        const float rotateSpeed = 95f;
        if (_sceneMode == GameSceneMode.Laboratory)
        {
            if (moveInput != 0f) _laboratory.MoveForward(moveSpeed * moveInput * dt);
            if (turnInput != 0f) _laboratory.Rotate(-rotateSpeed * turnInput * dt);
            if (strafeInput != 0f) _laboratory.MoveSideways(moveSpeed * strafeInput * dt);
            if (lookVerticalInput != 0f) _laboratory.LookVertical(rotateSpeed * lookVerticalInput * dt);
            UpdateLaboratoryZoomButtons();
            UpdateLaboratoryOfficeKeypadButton();
            return;
        }

        if (moveInput != 0f) _game.MoveForward(moveSpeed * moveInput * dt);
        if (turnInput != 0f) _game.Rotate(-rotateSpeed * turnInput * dt);
        if (strafeInput != 0f) _game.MoveSideways(moveSpeed * strafeInput * dt);

        if (_game.Level != _lastLevel || _game.Collected != _lastCollected || _game.ExitUnlocked != _lastExitUnlocked)
            UpdateObjective();
    }

    public override bool OnKeyDown([GeneratedEnum] Keycode keyCode, KeyEvent? e)
    {
        if (keyCode == Keycode.Escape || keyCode == Keycode.ButtonB)
        {
            Finish();
            return true;
        }

        if (_sceneMode == GameSceneMode.Laboratory &&
            keyCode == Keycode.Space &&
            _laboratory.IsNearOfficeKeypad &&
            !_laboratory.IsOfficeDoorUnlocked)
        {
            if (e == null || e.RepeatCount == 0)
                ShowOfficeKeypadDialog();
            return true;
        }

        if (_sceneMode == GameSceneMode.Laboratory &&
            keyCode is Keycode.ShiftLeft or Keycode.ShiftRight)
        {
            _heldKeys.Add(keyCode);
            _laboratory.SetRunHeld(true);
            UpdateLaboratoryPoseButtons();
            return true;
        }

        if (_sceneMode == GameSceneMode.Laboratory && keyCode == Keycode.C)
        {
            if (e == null || e.RepeatCount == 0)
                ToggleLaboratoryCrouch();
            return true;
        }

        if (_sceneMode == GameSceneMode.Laboratory &&
            (keyCode is Keycode.Plus or Keycode.Equals or Keycode.NumpadAdd || e?.UnicodeChar == '+'))
        {
            if (e == null || e.RepeatCount == 0)
                StepLaboratoryZoomIn();
            return true;
        }

        if (_sceneMode == GameSceneMode.Laboratory &&
            (keyCode is Keycode.Minus or Keycode.NumpadSubtract || e?.UnicodeChar == '-'))
        {
            if (e == null || e.RepeatCount == 0)
                StepLaboratoryZoomOut();
            return true;
        }

        var action = MapKeyToAction(keyCode);
        if (action == TouchControlAction.None)
            return base.OnKeyDown(keyCode, e);

        if (e == null || e.RepeatCount == 0)
        {
            _heldKeys.Add(keyCode);
            RebuildKeyControls();
        }
        return true;
    }

    public override bool OnKeyUp([GeneratedEnum] Keycode keyCode, KeyEvent? e)
    {
        if (_sceneMode == GameSceneMode.Laboratory &&
            keyCode is Keycode.ShiftLeft or Keycode.ShiftRight)
        {
            _heldKeys.Remove(keyCode);
            _laboratory.SetRunHeld(_heldKeys.Contains(Keycode.ShiftLeft) || _heldKeys.Contains(Keycode.ShiftRight));
            UpdateLaboratoryPoseButtons();
            return true;
        }

        var action = MapKeyToAction(keyCode);
        if (action == TouchControlAction.None)
            return base.OnKeyUp(keyCode, e);

        if (_heldKeys.Remove(keyCode))
            RebuildKeyControls();
        return true;
    }

    public override bool OnGenericMotionEvent(MotionEvent? e)
    {
        if (e == null)
            return base.OnGenericMotionEvent(e);

        if (_sceneMode == GameSceneMode.Laboratory &&
            e.Action == MotionEventActions.Scroll &&
            (_loadingOverlay == null || _loadingOverlay.Visibility != ViewStates.Visible) &&
            (_officeKeypadDialog is not { IsShowing: true }))
        {
            var vScroll = e.GetAxisValue(Axis.Vscroll);
            if (vScroll > 0f)
            {
                StepLaboratoryZoomIn();
                return true;
            }
            if (vScroll < 0f)
            {
                StepLaboratoryZoomOut();
                return true;
            }
        }

        if ((e.Source & InputSourceType.Joystick) == 0 || e.Action != MotionEventActions.Move)
            return base.OnGenericMotionEvent(e);

        var leftX = ApplyDeadzone(e.GetAxisValue(Axis.X));
        var leftY = ApplyDeadzone(e.GetAxisValue(Axis.Y));
        var rightX = ApplyDeadzone(e.GetAxisValue(Axis.Z));

        _stickMove = -leftY;
        _stickTurn = Math.Clamp(leftX + rightX, -1f, 1f);

        var leftTrigger = Math.Max(e.GetAxisValue(Axis.Ltrigger), e.GetAxisValue(Axis.Brake));
        var rightTrigger = Math.Max(e.GetAxisValue(Axis.Rtrigger), e.GetAxisValue(Axis.Gas));
        _stickStrafe = Math.Clamp(ApplyDeadzone(rightTrigger, 0.1f) - ApplyDeadzone(leftTrigger, 0.1f), -1f, 1f);

        var hatX = e.GetAxisValue(Axis.HatX);
        var hatY = e.GetAxisValue(Axis.HatY);
        var hat = TouchControlAction.None;
        if (hatY < -0.5f) hat |= TouchControlAction.Forward;
        if (hatY > 0.5f) hat |= TouchControlAction.Backward;
        if (hatX < -0.5f) hat |= TouchControlAction.Left;
        if (hatX > 0.5f) hat |= TouchControlAction.Right;
        _hatControls = hat;

        return true;
    }

    private static TouchControlAction MapKeyToAction(Keycode keyCode) => keyCode switch
    {
        Keycode.W or Keycode.DpadUp => TouchControlAction.Forward,
        Keycode.S or Keycode.DpadDown => TouchControlAction.Backward,
        Keycode.A or Keycode.DpadLeft => TouchControlAction.Left,
        Keycode.D or Keycode.DpadRight => TouchControlAction.Right,
        Keycode.Q or Keycode.ButtonL1 => TouchControlAction.StrafeLeft,
        Keycode.E or Keycode.ButtonR1 => TouchControlAction.StrafeRight,
        Keycode.PageUp => TouchControlAction.LookUp,
        Keycode.PageDown => TouchControlAction.LookDown,
        _ => TouchControlAction.None
    };

    private void RebuildKeyControls()
    {
        var next = TouchControlAction.None;
        foreach (var key in _heldKeys)
            next |= MapKeyToAction(key);
        _keyControls = next;
    }

    private static float ApplyDeadzone(float value, float deadzone = 0.18f)
    {
        var abs = MathF.Abs(value);
        if (abs <= deadzone)
            return 0f;
        var scaled = (abs - deadzone) / (1f - deadzone);
        return MathF.CopySign(Math.Clamp(scaled, 0f, 1f), value);
    }

    private void ResetControls()
    {
        _multiTouchControls?.Reset();
        _leftPointerActions.Clear();
        _rightPointerActions.Clear();
        _heldKeys.Clear();
        _laboratory.SetRunHeld(false);
        UpdateLaboratoryPoseButtons();
        _activeControls = TouchControlAction.None;
        _keyControls = TouchControlAction.None;
        _hatControls = TouchControlAction.None;
        _stickMove = 0f;
        _stickTurn = 0f;
        _stickStrafe = 0f;
        foreach (var button in _controlButtons.Values)
            button.Background = CreateButtonBackground(pressed: false);
    }

    private void AddLaboratoryOfficeKeypadButton(FrameLayout rootLayout)
    {
        _officeKeypadButton = new global::Android.Widget.Button(this)
        {
            Text = "Action",
            TextSize = 14,
            Typeface = Typeface.DefaultBold,
            Background = CreateCrouchButtonBackground(crouching: true),
            Focusable = false,
            FocusableInTouchMode = false,
            Visibility = ViewStates.Gone
        };
        _officeKeypadButton.SetTextColor(global::Android.Graphics.Color.White);
        _officeKeypadButton.SetAllCaps(false);
        _officeKeypadButton.SetPadding(Dp(20), Dp(10), Dp(20), Dp(10));
        _officeKeypadButton.Elevation = Dp(8);
        _officeKeypadButton.Click += (s, e) =>
        {
            if (_laboratory.IsNearOfficeKeypad && !_laboratory.IsOfficeDoorUnlocked)
                ShowOfficeKeypadDialog();
        };

        var buttonParams = new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent,
            ViewGroup.LayoutParams.WrapContent)
        {
            Gravity = GravityFlags.Bottom | GravityFlags.CenterHorizontal,
            BottomMargin = Dp(26)
        };
        rootLayout.AddView(_officeKeypadButton, buttonParams);
    }

    private void UpdateLaboratoryOfficeKeypadButton()
    {
        if (_officeKeypadButton == null)
            return;

        var isLoading = _loadingOverlay?.Visibility == ViewStates.Visible;
        var canAct = !isLoading && _laboratory.IsNearOfficeKeypad && !_laboratory.IsOfficeDoorUnlocked;
        var desiredVisibility = canAct ? ViewStates.Visible : ViewStates.Gone;
        if (_officeKeypadButton.Visibility != desiredVisibility)
            _officeKeypadButton.Visibility = desiredVisibility;
    }

    private void ShowOfficeKeypadDialog()
    {
        if (IsFinishing || IsDestroyed || _laboratory.IsOfficeDoorUnlocked)
            return;

        if (_officeKeypadDialog is { IsShowing: true })
            return;

        ResetControls();

        const string defaultPrompt = "Enter access code to unlock the Office door:";

        var container = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical
        };
        container.SetPadding(Dp(20), Dp(10), Dp(20), Dp(4));

        var statusLabel = new TextView(this)
        {
            Text = defaultPrompt,
            TextSize = 14,
            Gravity = GravityFlags.CenterHorizontal
        };
        var defaultStatusColors = statusLabel.TextColors;
        container.AddView(statusLabel, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = Dp(8)
        });

        var input = new EditText(this)
        {
            Hint = "PIN code",
            InputType = global::Android.Text.InputTypes.ClassNumber,
            Gravity = GravityFlags.CenterHorizontal,
            TextSize = 22,
            Typeface = Typeface.Monospace,
            ShowSoftInputOnFocus = false,
            ImeOptions = global::Android.Views.InputMethods.ImeAction.Done
        };
        input.SetFilters([new global::Android.Text.InputFilterLengthFilter(8)]);
        container.AddView(input, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = Dp(10)
        });

        void ClearError()
        {
            statusLabel.Text = defaultPrompt;
            if (defaultStatusColors != null)
                statusLabel.SetTextColor(defaultStatusColors);
        }

        void AppendDigit(char digit)
        {
            var current = input.Text ?? string.Empty;
            if (current.Length >= 8)
                return;
            var next = current + digit;
            input.Text = next;
            input.SetSelection(next.Length);
            ClearError();
        }

        void BackspaceDigit()
        {
            var current = input.Text ?? string.Empty;
            if (current.Length == 0)
                return;
            var next = current[..^1];
            input.Text = next;
            input.SetSelection(next.Length);
            ClearError();
        }

        void ClearDigits()
        {
            input.Text = string.Empty;
            ClearError();
        }

        var keypadGrid = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical
        };
        string[][] rows =
        [
            ["1", "2", "3"],
            ["4", "5", "6"],
            ["7", "8", "9"],
            ["C", "0", "\u232B"]
        ];
        var keyHeight = Dp(44);
        var keyGap = Dp(6);

        for (var r = 0; r < rows.Length; r++)
        {
            var rowLayout = new LinearLayout(this)
            {
                Orientation = Orientation.Horizontal
            };
            for (var c = 0; c < rows[r].Length; c++)
            {
                var label = rows[r][c];
                var isSecondary = label is "C" or "\u232B";
                var keyButton = CreateKeypadDigitButton(label, isSecondary);
                keyButton.Click += (s, e) =>
                {
                    if (label == "C")
                        ClearDigits();
                    else if (label == "\u232B")
                        BackspaceDigit();
                    else
                        AppendDigit(label[0]);
                };

                var keyParams = new LinearLayout.LayoutParams(0, keyHeight, 1f);
                if (c < rows[r].Length - 1)
                    keyParams.RightMargin = keyGap;
                rowLayout.AddView(keyButton, keyParams);
            }

            var rowParams = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent,
                ViewGroup.LayoutParams.WrapContent);
            if (r < rows.Length - 1)
                rowParams.BottomMargin = keyGap;
            keypadGrid.AddView(rowLayout, rowParams);
        }

        container.AddView(keypadGrid, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent));

        var scrollView = new global::Android.Widget.ScrollView(this);
        scrollView.AddView(container, new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent));

        var builder = new AlertDialog.Builder(this);
        builder.SetTitle("Office Door Keypad");
        builder.SetView(scrollView);
        builder.SetPositiveButton("Unlock", (EventHandler<global::Android.Content.DialogClickEventArgs>?)null);
        builder.SetNegativeButton("Cancel", (s, e) => { });

        var dialog = builder.Create();
        if (dialog == null)
            return;

        _officeKeypadDialog = dialog;
        dialog.DismissEvent += (s, e) =>
        {
            if (ReferenceEquals(_officeKeypadDialog, dialog))
                _officeKeypadDialog = null;
        };

        void TrySubmit()
        {
            var code = input.Text?.Trim() ?? string.Empty;
            if (_laboratory.TryUnlockOfficeDoor(code))
            {
                dialog.Dismiss();
                UpdateLaboratoryOfficeKeypadButton();
                Toast.MakeText(this, "Office door unlocked!", ToastLength.Short)?.Show();
            }
            else
            {
                statusLabel.Text = "Wrong code";
                statusLabel.SetTextColor(global::Android.Graphics.Color.Rgb(220, 38, 38));
                input.Text = string.Empty;
                input.RequestFocus();
            }
        }

        input.EditorAction += (s, e) =>
        {
            if (e.ActionId == global::Android.Views.InputMethods.ImeAction.Done ||
                e.Event?.KeyCode == Keycode.Enter)
            {
                TrySubmit();
                e.Handled = true;
            }
        };

        dialog.SetOnKeyListener(new DialogKeyListener((keyCode, keyEvent) =>
        {
            if (keyEvent == null)
                return false;

            if (TryMapHardwareDigitKey(keyCode, out var digit))
            {
                if (keyEvent.Action == KeyEventActions.Down)
                    AppendDigit(digit);
                return true;
            }

            if (keyCode == Keycode.Del)
            {
                if (keyEvent.Action == KeyEventActions.Down)
                    BackspaceDigit();
                return true;
            }

            if (keyCode is Keycode.Enter or Keycode.NumpadEnter)
            {
                if (keyEvent.Action == KeyEventActions.Down && keyEvent.RepeatCount == 0)
                    TrySubmit();
                return true;
            }

            if (keyCode == Keycode.Escape)
            {
                if (keyEvent.Action == KeyEventActions.Down)
                    dialog.Dismiss();
                return true;
            }

            return false;
        }));

        dialog.Window?.SetSoftInputMode(SoftInput.StateAlwaysHidden);
        dialog.Show();

        var unlockButton = dialog.GetButton((int)global::Android.Content.DialogButtonType.Positive);
        if (unlockButton != null)
            unlockButton.Click += (s, e) => TrySubmit();

        input.RequestFocus();
    }

    private global::Android.Widget.Button CreateKeypadDigitButton(string label, bool secondary)
    {
        var button = new global::Android.Widget.Button(this)
        {
            Text = label,
            TextSize = 18,
            Typeface = Typeface.DefaultBold,
            Background = CreateKeypadButtonBackground(secondary),
            Focusable = false,
            FocusableInTouchMode = false
        };
        button.SetTextColor(global::Android.Graphics.Color.White);
        button.SetAllCaps(false);
        button.SetMinimumWidth(0);
        button.SetMinimumHeight(0);
        button.SetMinWidth(0);
        button.SetMinHeight(0);
        button.SetPadding(0, 0, 0, 0);
        return button;
    }

    private StateListDrawable CreateKeypadButtonBackground(bool secondary)
    {
        var pressed = new GradientDrawable();
        pressed.SetShape(ShapeType.Rectangle);
        pressed.SetCornerRadius(Dp(10));
        pressed.SetColor(secondary
            ? global::Android.Graphics.Color.Argb(240, 127, 29, 29)
            : global::Android.Graphics.Color.Argb(240, 14, 116, 144));
        pressed.SetStroke(Dp(1.5f), global::Android.Graphics.Color.Argb(255, 94, 234, 212));

        var normal = new GradientDrawable();
        normal.SetShape(ShapeType.Rectangle);
        normal.SetCornerRadius(Dp(10));
        normal.SetColor(secondary
            ? global::Android.Graphics.Color.Argb(230, 71, 85, 105)
            : global::Android.Graphics.Color.Argb(235, 30, 41, 59));
        normal.SetStroke(Dp(1), global::Android.Graphics.Color.Argb(200, 100, 116, 139));

        var states = new StateListDrawable();
        states.AddState([global::Android.Resource.Attribute.StatePressed], pressed);
        states.AddState([], normal);
        return states;
    }

    private static bool TryMapHardwareDigitKey(Keycode keyCode, out char digit)
    {
        if (keyCode is >= Keycode.Num0 and <= Keycode.Num9)
        {
            digit = (char)('0' + (int)(keyCode - Keycode.Num0));
            return true;
        }
        if (keyCode is >= Keycode.Numpad0 and <= Keycode.Numpad9)
        {
            digit = (char)('0' + (int)(keyCode - Keycode.Numpad0));
            return true;
        }
        digit = '\0';
        return false;
    }

    private sealed class DialogKeyListener : Java.Lang.Object, global::Android.Content.IDialogInterfaceOnKeyListener
    {
        private readonly Func<Keycode, KeyEvent?, bool> _onKey;

        public DialogKeyListener(Func<Keycode, KeyEvent?, bool> onKey)
        {
            _onKey = onKey;
        }

        public bool OnKey(global::Android.Content.IDialogInterface? dialog, [GeneratedEnum] Keycode keyCode, KeyEvent? e) =>
            _onKey(keyCode, e);
    }

    private void AddLaboratoryLoadingOverlay(FrameLayout rootLayout)
    {
        _loadingOverlay = new FrameLayout(this)
        {
            Clickable = true,
            Focusable = true
        };
        _loadingOverlay.SetBackgroundColor(global::Android.Graphics.Color.Argb(232, 6, 10, 18));

        var cardBackground = new GradientDrawable();
        cardBackground.SetShape(ShapeType.Rectangle);
        cardBackground.SetCornerRadius(Dp(18));
        cardBackground.SetColor(global::Android.Graphics.Color.Argb(245, 16, 24, 39));
        cardBackground.SetStroke(Dp(1.5f), global::Android.Graphics.Color.Argb(200, 34, 211, 238));

        var card = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            Background = cardBackground
        };
        card.SetPadding(Dp(24), Dp(22), Dp(24), Dp(22));
        card.SetGravity(GravityFlags.CenterHorizontal);

        var titleLabel = new TextView(this)
        {
            Text = "Loading Laboratory...",
            TextSize = 18,
            Typeface = Typeface.DefaultBold
        };
        titleLabel.SetTextColor(global::Android.Graphics.Color.Rgb(248, 250, 252));
        card.AddView(titleLabel, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent,
            ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = Dp(8)
        });

        _loadingStatusLabel = new TextView(this)
        {
            Text = "Preparing laboratory...",
            TextSize = 13
        };
        _loadingStatusLabel.SetTextColor(global::Android.Graphics.Color.Rgb(148, 163, 184));
        card.AddView(_loadingStatusLabel, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent,
            ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = Dp(14)
        });

        var trackDrawable = new GradientDrawable();
        trackDrawable.SetShape(ShapeType.Rectangle);
        trackDrawable.SetCornerRadius(Dp(6));
        trackDrawable.SetColor(global::Android.Graphics.Color.Argb(255, 30, 41, 59));

        var fillDrawable = new GradientDrawable();
        fillDrawable.SetShape(ShapeType.Rectangle);
        fillDrawable.SetCornerRadius(Dp(6));
        fillDrawable.SetColor(global::Android.Graphics.Color.Argb(255, 34, 211, 238));

        var clipFill = new ClipDrawable(fillDrawable, GravityFlags.Left, ClipDrawableOrientation.Horizontal);
        var layerDrawable = new LayerDrawable([trackDrawable, clipFill]);
        layerDrawable.SetId(0, global::Android.Resource.Id.Background);
        layerDrawable.SetId(1, global::Android.Resource.Id.Progress);

        _loadingProgressBar = new global::Android.Widget.ProgressBar(
            this,
            null,
            global::Android.Resource.Attribute.ProgressBarStyleHorizontal)
        {
            Indeterminate = false,
            Max = 100,
            Progress = 0,
            ProgressDrawable = layerDrawable
        };
        card.AddView(_loadingProgressBar, new LinearLayout.LayoutParams(
            Dp(260),
            Dp(10))
        {
            BottomMargin = Dp(10)
        });

        _loadingPercentLabel = new TextView(this)
        {
            Text = "0%",
            TextSize = 13,
            Typeface = Typeface.DefaultBold
        };
        _loadingPercentLabel.SetTextColor(global::Android.Graphics.Color.Rgb(103, 232, 249));
        card.AddView(_loadingPercentLabel, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent,
            ViewGroup.LayoutParams.WrapContent));

        var cardParams = new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent,
            ViewGroup.LayoutParams.WrapContent)
        {
            Gravity = GravityFlags.Center
        };
        _loadingOverlay.AddView(card, cardParams);

        rootLayout.AddView(_loadingOverlay, new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.MatchParent));
    }

    private void StartLaboratorySceneLoad()
    {
        _laboratoryLoadCts?.Cancel();
        _laboratoryLoadCts?.Dispose();
        _laboratoryLoadCts = new CancellationTokenSource();
        var token = _laboratoryLoadCts.Token;

        var quality = _graphicsQuality;
        _ = System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                var scene = LaboratoryScene.CreateScene(ReportLaboratoryLoadingProgress, token, quality);
                if (!token.IsCancellationRequested)
                    _laboratoryRenderer?.SetScene(scene);
            }
            catch (System.OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                RunOnUiThread(() =>
                {
                    if (IsFinishing || IsDestroyed)
                        return;
                    if (_loadingStatusLabel != null)
                        _loadingStatusLabel.Text = $"Load failed: {ex.Message}";
                });
            }
        }, token);
    }

    private void ReportLaboratoryLoadingProgress(float progress, string status)
    {
        var percent = (int)MathF.Round(Math.Clamp(progress, 0f, 1f) * 100f);
        RunOnUiThread(() =>
        {
            if (IsFinishing || IsDestroyed)
                return;
            if (_loadingProgressBar != null)
                _loadingProgressBar.Progress = percent;
            if (_loadingPercentLabel != null)
                _loadingPercentLabel.Text = $"{percent}%";
            if (_loadingStatusLabel != null)
                _loadingStatusLabel.Text = status;
        });
    }

    private void OnLaboratorySceneReady()
    {
        RunOnUiThread(() =>
        {
            if (IsFinishing || IsDestroyed)
                return;
            if (_loadingOverlay != null)
                _loadingOverlay.Visibility = ViewStates.Gone;
            UpdateLaboratoryZoomButtons(force: true);
            UpdateLaboratoryOfficeKeypadButton();
        });
    }

    private global::Android.Widget.Button CreateLaboratoryHeaderZoomButton(string label)
    {
        var button = new global::Android.Widget.Button(this)
        {
            Text = label,
            TextSize = 15,
            Typeface = Typeface.DefaultBold,
            Background = CreateCrouchButtonBackground(crouching: false),
            Focusable = false,
            FocusableInTouchMode = false
        };
        button.SetTextColor(global::Android.Graphics.Color.White);
        button.SetAllCaps(false);
        button.SetMinimumWidth(0);
        button.SetMinimumHeight(0);
        button.SetMinWidth(0);
        button.SetMinHeight(0);
        button.SetPadding(0, 0, 0, 0);
        return button;
    }

    private void StepLaboratoryZoomIn()
    {
        _laboratory.ZoomIn();
        UpdateLaboratoryZoomButtons();
    }

    private void StepLaboratoryZoomOut()
    {
        _laboratory.ZoomOut();
        UpdateLaboratoryZoomButtons();
    }

    private void UpdateLaboratoryZoomButtons(bool force = false)
    {
        if (_zoomInButton == null || _zoomOutButton == null)
            return;

        var canIn = _laboratory.CanZoomIn;
        var canOut = _laboratory.CanZoomOut;
        var active = _laboratory.ZoomLevel > 1e-4f;
        if (!force && canIn == _lastZoomCanIn && canOut == _lastZoomCanOut && active == _lastZoomActive)
            return;

        _lastZoomCanIn = canIn;
        _lastZoomCanOut = canOut;
        _lastZoomActive = active;

        _zoomInButton.Enabled = canIn;
        _zoomInButton.Alpha = canIn ? 1f : 0.42f;
        _zoomInButton.Background = CreateCrouchButtonBackground(crouching: active);

        _zoomOutButton.Enabled = canOut;
        _zoomOutButton.Alpha = canOut ? 1f : 0.42f;
        _zoomOutButton.Background = CreateCrouchButtonBackground(crouching: active);
    }

    private void ToggleLaboratoryRun()
    {
        _laboratory.ToggleRun();
        UpdateLaboratoryPoseButtons(force: true);
    }

    private void ToggleLaboratoryCrouch()
    {
        _laboratory.ToggleCrouch();
        UpdateLaboratoryPoseButtons(force: true);
    }

    private void UpdateLaboratoryPoseButtons(bool force = false)
    {
        var running = _laboratory.IsRunning;
        var crouching = _laboratory.IsCrouching;
        if (!force && running == _lastIsRunning && crouching == _lastIsCrouching)
            return;

        _lastIsRunning = running;
        _lastIsCrouching = crouching;

        if (_runButton != null)
            _runButton.Background = CreateCrouchButtonBackground(crouching: running);

        if (_crouchButton != null)
        {
            _crouchButton.Text = crouching ? "Stand" : "Crouch";
            _crouchButton.Background = CreateCrouchButtonBackground(crouching);
        }
    }

    private GradientDrawable CreateCrouchButtonBackground(bool crouching)
    {
        var drawable = new GradientDrawable();
        drawable.SetShape(ShapeType.Rectangle);
        drawable.SetCornerRadius(Dp(10));
        drawable.SetColor(crouching
            ? global::Android.Graphics.Color.Argb(225, 14, 116, 144)
            : global::Android.Graphics.Color.Argb(215, 51, 65, 85));
        drawable.SetStroke(
            Dp(1),
            crouching
                ? global::Android.Graphics.Color.Argb(245, 94, 234, 212)
                : global::Android.Graphics.Color.Argb(180, 148, 163, 184));
        return drawable;
    }

    private int Dp(float value) =>
        (int)MathF.Round(TypedValue.ApplyDimension(ComplexUnitType.Dip, value, Resources?.DisplayMetrics));

    private sealed class SafeAreaInsetsListener : Java.Lang.Object, global::Android.Views.View.IOnApplyWindowInsetsListener
    {
        private readonly Action<int, int, int, int> _onInsets;

        public SafeAreaInsetsListener(Action<int, int, int, int> onInsets)
        {
            _onInsets = onInsets;
        }

        public WindowInsets OnApplyWindowInsets(global::Android.Views.View v, WindowInsets insets)
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(30))
            {
                var safe = insets.GetInsets(WindowInsets.Type.SystemBars() | WindowInsets.Type.DisplayCutout());
                _onInsets(safe.Left, safe.Top, safe.Right, safe.Bottom);
            }
            return insets;
        }
    }

    private void UpdateObjective()
    {
        if (_objectiveLabel == null)
            return;

        if (_sceneMode != GameSceneMode.Labyrinth)
        {
            _objectiveLabel.Text = _sceneMode == GameSceneMode.SpaceDemo
                ? LocalizationManager.GetString("EnterpriseInOrbit")
                : "WASD move · Shift run · C crouch · +/-/wheel zoom · Space action";
            return;
        }

        _lastLevel = _game.Level;
        _lastCollected = _game.Collected;
        _lastExitUnlocked = _game.ExitUnlocked;
        var objective = _game.ExitUnlocked
            ? LocalizationManager.GetString("ExitUnlocked")
            : LocalizationManager.GetString("CollectDiamonds");
        _objectiveLabel.Text = LocalizationManager.GetString(
            "LevelFormat",
            _lastLevel,
            _lastCollected,
            _game.DiamondGoal,
            objective);
    }

    private static void OnLevelCompleted(int nextLevel) =>
        GameProgressStore.SaveLevel(nextLevel);

    protected override void OnResume()
    {
        base.OnResume();
        _glSurfaceView?.OnResume();
        _lastControlTime = _controlClock.Elapsed.TotalSeconds;
        if (_controlTick != null)
            _controlHandler?.Post(_controlTick);
    }

    protected override void OnPause()
    {
        if (_controlTick != null)
            _controlHandler?.RemoveCallbacks(_controlTick);
        ResetControls();
        _glSurfaceView?.OnPause();
        base.OnPause();
    }

    protected override void OnDestroy()
    {
        _officeKeypadDialog?.Dismiss();
        _officeKeypadDialog = null;
        _laboratoryLoadCts?.Cancel();
        _laboratoryLoadCts?.Dispose();
        _laboratoryLoadCts = null;
        _game.LevelCompleted -= OnLevelCompleted;
        _game.SoundRequested -= _soundPlayer.Play;
        _soundPlayer.PlaybackFinished -= _game.NotifySoundPlaybackFinished;
        _soundPlayer.Dispose();
        base.OnDestroy();
    }
}

public class CubeRenderer : Java.Lang.Object, GLSurfaceView.IRenderer
{
    private int _program;
    private int _uMvpMatrixLoc;
    private int _aPositionLoc;
    private int _aColorLoc;

    private FloatBuffer? _vertexBuffer;
    private FloatBuffer? _colorBuffer;
    private ByteBuffer? _indexBuffer;

    private readonly float[] _vpMatrix = new float[16];
    private readonly float[] _projectionMatrix = new float[16];
    private readonly float[] _viewMatrix = new float[16];
    private readonly float[] _rotationMatrixX = new float[16];
    private readonly float[] _rotationMatrixY = new float[16];
    private readonly float[] _modelMatrix = new float[16];
    private readonly float[] _mvpMatrix = new float[16];

    private readonly Stopwatch _stopwatch = Stopwatch.StartNew();

    // 8 vertices for 3D Cube (X, Y, Z)
    private readonly float[] _vertices = {
        -0.5f, -0.5f,  0.5f,
         0.5f, -0.5f,  0.5f,
         0.5f,  0.5f,  0.5f,
        -0.5f,  0.5f,  0.5f,
        -0.5f, -0.5f, -0.5f,
         0.5f, -0.5f, -0.5f,
         0.5f,  0.5f, -0.5f,
        -0.5f,  0.5f, -0.5f
    };

    // Vibrant RGB Colors for 8 vertices
    private readonly float[] _colors = {
        1.0f, 0.2f, 0.2f, // Red
        0.2f, 1.0f, 0.2f, // Green
        0.2f, 0.4f, 1.0f, // Blue
        1.0f, 1.0f, 0.2f, // Yellow
        1.0f, 0.2f, 1.0f, // Magenta
        0.2f, 1.0f, 1.0f, // Cyan
        1.0f, 0.6f, 0.2f, // Orange
        0.9f, 0.9f, 0.9f  // White
    };

    // 12 triangles (36 indices) for 6 cube faces
    private readonly byte[] _indices = {
        0, 1, 2,  2, 3, 0, // Front
        1, 5, 6,  6, 2, 1, // Right
        5, 4, 7,  7, 6, 5, // Back
        4, 0, 3,  3, 7, 4, // Left
        3, 2, 6,  6, 7, 3, // Top
        4, 5, 1,  1, 0, 4  // Bottom
    };

    public void OnSurfaceCreated(KhronosGL10? gl, KhronosEglConfig? config)
    {
        GLES20.GlEnable(GLES20.GlDepthTest);
        GLES20.GlClearColor(0.10f, 0.12f, 0.16f, 1.0f);

        // Vertex buffer
        ByteBuffer vbb = ByteBuffer.AllocateDirect(_vertices.Length * 4);
        vbb.Order(ByteOrder.NativeOrder());
        _vertexBuffer = vbb.AsFloatBuffer();
        _vertexBuffer.Put(_vertices);
        _vertexBuffer.Position(0);

        // Color buffer
        ByteBuffer cbb = ByteBuffer.AllocateDirect(_colors.Length * 4);
        cbb.Order(ByteOrder.NativeOrder());
        _colorBuffer = cbb.AsFloatBuffer();
        _colorBuffer.Put(_colors);
        _colorBuffer.Position(0);

        // Index buffer
        _indexBuffer = ByteBuffer.AllocateDirect(_indices.Length);
        _indexBuffer.Put(_indices);
        _indexBuffer.Position(0);

        // Compile shaders
        string vertexShaderCode = @"
uniform mat4 uMVPMatrix;
attribute vec4 aPosition;
attribute vec4 aColor;
varying vec4 vColor;

void main() {
    gl_Position = uMVPMatrix * aPosition;
    vColor = aColor;
}";

        string fragmentShaderCode = @"
precision mediump float;
varying vec4 vColor;

void main() {
    gl_FragColor = vColor;
}";

        int vertexShader = LoadShader(GLES20.GlVertexShader, vertexShaderCode);
        int fragmentShader = LoadShader(GLES20.GlFragmentShader, fragmentShaderCode);

        _program = GLES20.GlCreateProgram();
        GLES20.GlAttachShader(_program, vertexShader);
        GLES20.GlAttachShader(_program, fragmentShader);
        GLES20.GlLinkProgram(_program);

        _uMvpMatrixLoc = GLES20.GlGetUniformLocation(_program, "uMVPMatrix");
        _aPositionLoc = GLES20.GlGetAttribLocation(_program, "aPosition");
        _aColorLoc = GLES20.GlGetAttribLocation(_program, "aColor");
    }

    public void OnSurfaceChanged(KhronosGL10? gl, int width, int height)
    {
        GLES20.GlViewport(0, 0, width, height);

        float ratio = (float)width / (height > 0 ? height : 1);
        global::Android.Opengl.Matrix.FrustumM(_projectionMatrix, 0, -ratio, ratio, -1, 1, 1.5f, 50.0f);
    }

    public void OnDrawFrame(KhronosGL10? gl)
    {
        GLES20.GlClear(GLES20.GlColorBufferBit | GLES20.GlDepthBufferBit);

        GLES20.GlUseProgram(_program);

        // Set eye position
        global::Android.Opengl.Matrix.SetLookAtM(_viewMatrix, 0, 0, 1.2f, 3.2f, 0f, 0f, 0f, 0f, 1.0f, 0.0f);
        global::Android.Opengl.Matrix.MultiplyMM(_vpMatrix, 0, _projectionMatrix, 0, _viewMatrix, 0);

        // Continuous rotation
        float time = (float)_stopwatch.Elapsed.TotalSeconds;
        float angleX = time * 45.0f;
        float angleY = time * 65.0f;

        global::Android.Opengl.Matrix.SetRotateM(_rotationMatrixX, 0, angleX, 1.0f, 0.0f, 0.0f);
        global::Android.Opengl.Matrix.SetRotateM(_rotationMatrixY, 0, angleY, 0.0f, 1.0f, 0.0f);
        global::Android.Opengl.Matrix.MultiplyMM(_modelMatrix, 0, _rotationMatrixX, 0, _rotationMatrixY, 0);

        // Combine MVP
        global::Android.Opengl.Matrix.MultiplyMM(_mvpMatrix, 0, _vpMatrix, 0, _modelMatrix, 0);
        GLES20.GlUniformMatrix4fv(_uMvpMatrixLoc, 1, false, _mvpMatrix, 0);

        // Pass position
        GLES20.GlEnableVertexAttribArray(_aPositionLoc);
        GLES20.GlVertexAttribPointer(_aPositionLoc, 3, GLES20.GlFloat, false, 0, _vertexBuffer);

        // Pass color
        GLES20.GlEnableVertexAttribArray(_aColorLoc);
        GLES20.GlVertexAttribPointer(_aColorLoc, 3, GLES20.GlFloat, false, 0, _colorBuffer);

        // Draw indexed cube
        GLES20.GlDrawElements(GLES20.GlTriangles, 36, GLES20.GlUnsignedByte, _indexBuffer);

        GLES20.GlDisableVertexAttribArray(_aPositionLoc);
        GLES20.GlDisableVertexAttribArray(_aColorLoc);
    }

    private static int LoadShader(int type, string shaderCode)
    {
        int shader = GLES20.GlCreateShader(type);
        GLES20.GlShaderSource(shader, shaderCode);
        GLES20.GlCompileShader(shader);
        return shader;
    }
}
#endif
