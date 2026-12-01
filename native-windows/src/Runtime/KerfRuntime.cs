using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using Kerf.Engine;
using Kerf.Engine.Animation;
using Kerf.IO;
using Kerf.Model;

namespace Kerf.Runtime
{
    public class KerfRuntime : IBehaviourRuntime
    {
        private sealed class LayerRestSnapshot
        {
            public double Opacity;
            public double CornerRadius;
            public double CornerRadiusTopLeft;
            public double CornerRadiusTopRight;
            public double CornerRadiusBottomRight;
            public double CornerRadiusBottomLeft;
            public double StrokeWidth;
            public double StrokeTrimStart;
            public double StrokeTrimEnd;
            public double StrokeTrimOffset;
            public double StrokeTaperStart;
            public double StrokeTaperEnd;
            public bool HasStroke;
            public VectorGeometry Geometry;
        }

        private KerfDocument _document;
        private StateMachineRuntime _stateMachineRuntime;
        private Clip _activeClip;
        private ClipInstance _clipInstance;
        private readonly Dictionary<uint, VectorGeometry> _restGeometryById = new Dictionary<uint, VectorGeometry>();
        private readonly Dictionary<string, LayerRestSnapshot> _restPoseByLayerId = new Dictionary<string, LayerRestSnapshot>(StringComparer.Ordinal);
        private readonly List<string> _runtimeErrors = new List<string>();
        private readonly List<string> _eventHistory = new List<string>();
        private readonly RenderPose _scratchPose = new RenderPose();
        private double _currentTime;
        private int _lastReportedState = -1;
        private bool _isPlaying;
        private double _playbackSpeed = 1.0;
        private bool _reducedMotion = false;
        private double _viewportWidth = 800.0;
        private double _viewportHeight = 600.0;
        private bool _clipCompletedNotified = false;

        public event EventHandler<string> StateChanged;
        public event EventHandler<StateMachineDiagnosticEventArgs> RuntimeDiagnostic;
        public event EventHandler<StateMachineAnimationEventArgs> AnimationLifecycle;

        public KerfDocument Document
        {
            get { return _document; }
        }

        public StateMachineRuntime StateMachine
        {
            get { return _stateMachineRuntime; }
        }

        public double CurrentTime
        {
            get { return _currentTime; }
        }

        public Clip ActiveClip
        {
            get { return _activeClip; }
        }

        public bool IsPlaying
        {
            get { return _isPlaying; }
        }

        public double PlaybackSpeed
        {
            get { return _playbackSpeed; }
            set
            {
                if (double.IsNaN(value) || double.IsInfinity(value)) _playbackSpeed = 1.0;
                else _playbackSpeed = Math.Max(0.05, Math.Min(10.0, value));
            }
        }

        public bool ReducedMotion
        {
            get { return _reducedMotion; }
            set
            {
                _reducedMotion = value;
                if (_stateMachineRuntime != null) _stateMachineRuntime.ReducedMotion = value;
            }
        }

        public double ViewportWidth
        {
            get { return _viewportWidth; }
        }

        public double ViewportHeight
        {
            get { return _viewportHeight; }
        }

        public KerfRuntime()
        {
            _currentTime = 0.0;
        }

        public void LoadFile(string filePath)
        {
            if (string.IsNullOrEmpty(filePath))
            {
                throw new ArgumentNullException("filePath");
            }
            if (!File.Exists(filePath))
            {
                throw new FileNotFoundException("Kerf file not found: " + filePath);
            }

            KerfDocument doc = StorageManager.LoadDocument(filePath);
            LoadDocument(doc);
        }

        public void LoadPackage(string kfxFilePath)
        {
            if (string.IsNullOrEmpty(kfxFilePath))
            {
                throw new ArgumentNullException("kfxFilePath");
            }
            if (!File.Exists(kfxFilePath))
            {
                throw new FileNotFoundException("KFX package not found: " + kfxFilePath);
            }

            var doc = KfxPackage.ImportPackage(kfxFilePath);
            LoadDocument(doc);
        }

        public void LoadDocument(KerfDocument doc)
        {
            if (doc == null)
            {
                throw new ArgumentNullException("doc");
            }

            UnsubscribeStateMachineEvents();

            _document = doc;
            _currentTime = 0.0;
            _lastReportedState = -1;
            _clipCompletedNotified = false;
            _isPlaying = false;
            _restGeometryById.Clear();
            _restPoseByLayerId.Clear();
            _runtimeErrors.Clear();
            _eventHistory.Clear();

            Page documentPage = _document.GetActivePage();
            if (documentPage != null)
            {
                foreach (LayerNode layer in documentPage.GetAllLayersFlat())
                {
                    if (layer == null) continue;
                    CaptureRestPoseForLayer(layer);
                    if (layer.Type == ElementType.Frame && layer.Width > 0 && layer.Height > 0 && _viewportWidth == 800.0 && _viewportHeight == 600.0)
                    {
                        _viewportWidth = layer.Width;
                        _viewportHeight = layer.Height;
                    }
                    if (layer.Type == ElementType.Path)
                    {
                        _restGeometryById[PropertyBinder.GetNumericNodeId(layer.Id)] = layer.Geometry != null ? layer.Geometry.Clone() : null;
                    }
                }
            }

            if (_document.Animation != null)
            {
                var clips = _document.Animation.Clips != null
                    ? _document.Animation.Clips
                    : new List<Clip>();

                if (_document.Animation.StateMachine != null &&
                    _document.Animation.StateMachine.Layers != null &&
                    _document.Animation.StateMachine.Layers.Count > 0)
                {
                    _stateMachineRuntime = new StateMachineRuntime(_document.Animation.StateMachine, clips);
                    _stateMachineRuntime.ReducedMotion = _reducedMotion;
                    _stateMachineRuntime.RestPose = BuildNumericRestPose();
                    SubscribeStateMachineEvents();
                }
                else
                {
                    _stateMachineRuntime = null;
                }

                if (clips.Count > 0)
                {
                    _activeClip = clips.FirstOrDefault(c => c.Id == _document.Animation.ActiveClipId);
                    if (_activeClip == null) _activeClip = clips[0];
                    _clipInstance = new ClipInstance(0);
                    _clipInstance.Time = _activeClip.GetNormalizedWorkAreaStart();
                }
                else
                {
                    _activeClip = null;
                    _clipInstance = null;
                }
            }
            else
            {
                _stateMachineRuntime = null;
                _activeClip = null;
                _clipInstance = null;
            }
        }

        private void CaptureRestPoseForLayer(LayerNode layer)
        {
            if (layer == null || string.IsNullOrEmpty(layer.Id)) return;
            var snap = new LayerRestSnapshot
            {
                Opacity = layer.Opacity,
                CornerRadius = layer.CornerRadius,
                CornerRadiusTopLeft = layer.CornerRadiusTopLeft,
                CornerRadiusTopRight = layer.CornerRadiusTopRight,
                CornerRadiusBottomRight = layer.CornerRadiusBottomRight,
                CornerRadiusBottomLeft = layer.CornerRadiusBottomLeft,
                Geometry = layer.Geometry != null ? layer.Geometry.Clone() : null
            };
            if (layer.Strokes != null && layer.Strokes.Count > 0 && layer.Strokes[0] != null)
            {
                var st = layer.Strokes[0];
                snap.HasStroke = true;
                snap.StrokeWidth = st.Width;
                snap.StrokeTrimStart = st.TrimStart;
                snap.StrokeTrimEnd = st.TrimEnd;
                snap.StrokeTrimOffset = st.TrimOffset;
                snap.StrokeTaperStart = st.TaperStart;
                snap.StrokeTaperEnd = st.TaperEnd;
            }
            _restPoseByLayerId[layer.Id] = snap;
        }

        private Dictionary<uint, Dictionary<ushort, double>> BuildNumericRestPose()
        {
            var rest = new Dictionary<uint, Dictionary<ushort, double>>();
            if (_document == null) return rest;
            Page page = _document.GetActivePage();
            if (page == null) return rest;
            foreach (LayerNode layer in page.GetAllLayersFlat())
            {
                if (layer == null || string.IsNullOrEmpty(layer.Id)) continue;
                uint id = PropertyBinder.GetNumericNodeId(layer.Id);
                var dict = new Dictionary<ushort, double>();
                dict[(ushort)PropKey.X] = layer.X;
                dict[(ushort)PropKey.Y] = layer.Y;
                dict[(ushort)PropKey.Width] = layer.Width;
                dict[(ushort)PropKey.Height] = layer.Height;
                dict[(ushort)PropKey.VisualWidth] = layer.Width;
                dict[(ushort)PropKey.VisualHeight] = layer.Height;
                dict[(ushort)PropKey.Rotation] = layer.Rotation;
                dict[(ushort)PropKey.Opacity] = layer.Opacity;
                dict[(ushort)PropKey.CornerRadius] = layer.CornerRadius;
                dict[(ushort)PropKey.ScaleX] = 1.0;
                dict[(ushort)PropKey.ScaleY] = 1.0;
                dict[(ushort)PropKey.AnchorX] = 0.5;
                dict[(ushort)PropKey.AnchorY] = 0.5;
                rest[id] = dict;
            }
            return rest;
        }

        private void SubscribeStateMachineEvents()
        {
            if (_stateMachineRuntime == null) return;
            _stateMachineRuntime.DiagnosticOccurred += OnStateMachineDiagnostic;
            _stateMachineRuntime.EventReported += OnStateMachineEventReported;
            _stateMachineRuntime.TransitionCompleted += OnStateMachineTransitionCompleted;
            _stateMachineRuntime.AnimationLifecycle += OnStateMachineAnimationLifecycle;
        }

        private void UnsubscribeStateMachineEvents()
        {
            if (_stateMachineRuntime == null) return;
            _stateMachineRuntime.DiagnosticOccurred -= OnStateMachineDiagnostic;
            _stateMachineRuntime.EventReported -= OnStateMachineEventReported;
            _stateMachineRuntime.TransitionCompleted -= OnStateMachineTransitionCompleted;
            _stateMachineRuntime.AnimationLifecycle -= OnStateMachineAnimationLifecycle;
        }

        private void OnStateMachineDiagnostic(object sender, StateMachineDiagnosticEventArgs e)
        {
            if (e == null) return;
            if (e.IsError)
            {
                _runtimeErrors.Add(string.Format("[{0}] {1}", e.Code, e.Message));
            }
            if (RuntimeDiagnostic != null)
            {
                RuntimeDiagnostic(this, e);
            }
        }

        private void OnStateMachineEventReported(object sender, string eventName)
        {
            if (!string.IsNullOrEmpty(eventName))
            {
                _eventHistory.Add(eventName);
                if (_eventHistory.Count > 512) _eventHistory.RemoveAt(0);
            }
        }

        private void OnStateMachineTransitionCompleted(object sender, StateMachineTransitionEventArgs e)
        {
            if (e != null && e.LayerIndex == 0 && !string.IsNullOrEmpty(e.ToStateName))
            {
                _lastReportedState = e.ToStateIndex;
                if (StateChanged != null)
                {
                    StateChanged(this, e.ToStateName);
                }
            }
        }

        private void OnStateMachineAnimationLifecycle(object sender, StateMachineAnimationEventArgs e)
        {
            if (e != null && AnimationLifecycle != null)
            {
                AnimationLifecycle(this, e);
            }
        }

        public void SetActiveClip(uint clipId)
        {
            if (_document != null && _document.Animation != null && _document.Animation.Clips != null)
            {
                var clip = _document.Animation.Clips.FirstOrDefault(c => c.Id == clipId);
                if (clip != null)
                {
                    _activeClip = clip;
                    _clipInstance = new ClipInstance(0);
                    _clipInstance.Time = clip.GetNormalizedWorkAreaStart();
                    _clipCompletedNotified = false;
                }
            }
        }

        public void SetActiveClip(string clipName)
        {
            if (_document != null && _document.Animation != null && _document.Animation.Clips != null)
            {
                var clip = _document.Animation.Clips.FirstOrDefault(
                    c => string.Equals(c.Name, clipName, StringComparison.OrdinalIgnoreCase));
                if (clip != null)
                {
                    _activeClip = clip;
                    _clipInstance = new ClipInstance(0);
                    _clipInstance.Time = clip.GetNormalizedWorkAreaStart();
                    _clipCompletedNotified = false;
                }
            }
        }

        public void Start()
        {
            _isPlaying = true;
            Update(0.0, _scratchPose);
        }

        public void Pause()
        {
            _isPlaying = false;
        }

        public void Resume()
        {
            _isPlaying = true;
        }

        public void Reset()
        {
            _isPlaying = false;
            _currentTime = 0.0;
            _lastReportedState = -1;
            _clipCompletedNotified = false;
            _runtimeErrors.Clear();
            _eventHistory.Clear();
            RestoreAllRestPoses();
            if (_stateMachineRuntime != null)
            {
                _stateMachineRuntime.Reset();
                _stateMachineRuntime.ReportedEvents.Clear();
            }
            if (_activeClip != null)
            {
                _clipInstance = new ClipInstance(0);
                _clipInstance.Time = _activeClip.GetNormalizedWorkAreaStart();
            }
            Update(0.0, _scratchPose);
        }

        public void RestartAnimation()
        {
            _clipCompletedNotified = false;
            if (_activeClip != null)
            {
                _clipInstance = new ClipInstance(0);
                _clipInstance.Time = _activeClip.GetNormalizedWorkAreaStart();
            }
            if (_stateMachineRuntime != null && _stateMachineRuntime.Definition != null && _stateMachineRuntime.LayerRuntimes != null)
            {
                for (int i = 0; i < _stateMachineRuntime.LayerRuntimes.Count && i < _stateMachineRuntime.Definition.Layers.Count; i++)
                {
                    var layerDef = _stateMachineRuntime.Definition.Layers[i];
                    var layerRt = _stateMachineRuntime.LayerRuntimes[i];
                    if (layerDef == null || layerRt == null) continue;
                    layerRt.TimeInCurrentState = 0.0;
                    layerRt.OneShotCompletedNotified = false;
                    layerRt.IsFinished = false;
                    if (layerRt.CurTime != null)
                    {
                        double startTime = 0.0;
                        if (layerRt.CurrentState >= 0 && layerRt.CurrentState < layerDef.States.Count)
                        {
                            var st = layerDef.States[layerRt.CurrentState];
                            if (st != null && st.Kind == StateKind.Animation && st.ClipIndex >= 0 && st.ClipIndex < _stateMachineRuntime.Clips.Count)
                            {
                                startTime = _stateMachineRuntime.Clips[st.ClipIndex].GetNormalizedWorkAreaStart();
                            }
                        }
                        layerRt.CurTime.Time = startTime;
                        layerRt.CurTime.Direction = 1;
                    }
                }
            }
            Update(0.0, _scratchPose);
        }

        public void Step(double dt)
        {
            Update(dt, _scratchPose);
        }

        public bool TriggerEvent(string name)
        {
            if (_stateMachineRuntime == null)
            {
                RecordError("MISSING_STATE_MACHINE", string.Format("Cannot trigger event '{0}': no active state machine.", name));
                return false;
            }
            string error;
            if (_stateMachineRuntime.TryFireTrigger(name, out error))
            {
                _eventHistory.Add("Trigger:" + name);
                return true;
            }
            return false;
        }

        public bool SetInput(string name, object value)
        {
            if (_stateMachineRuntime == null)
            {
                RecordError("MISSING_STATE_MACHINE", string.Format("Cannot set input '{0}': no active state machine.", name));
                return false;
            }
            string error;
            return _stateMachineRuntime.TrySetInputValue(name, value, out error);
        }

        public bool DispatchPointerEvent(string layerTarget, PointerEventKind kind, System.Windows.Point? canvasPt = null)
        {
            if (_stateMachineRuntime == null)
            {
                RecordError("MISSING_STATE_MACHINE", string.Format("Cannot dispatch pointer event '{0}': no active state machine.", kind));
                return false;
            }
            uint targetId = 0u;
            Rect? targetBounds = null;
            if (!string.IsNullOrEmpty(layerTarget) && !string.Equals(layerTarget, "Canvas", StringComparison.OrdinalIgnoreCase))
            {
                LayerNode layer = FindLayerByIdOrName(layerTarget);
                if (layer == null)
                {
                    RecordError("MISSING_TARGET_LAYER", string.Format("Target layer '{0}' not found for pointer event '{1}'.", layerTarget, kind));
                    return false;
                }
                targetId = PropertyBinder.GetNumericNodeId(layer.Id);
                targetBounds = new Rect(layer.X, layer.Y, Math.Max(1.0, layer.Width), Math.Max(1.0, layer.Height));
            }
            _stateMachineRuntime.OnPointerEvent(new List<uint> { targetId }, kind, canvasPt, targetBounds, null);
            _eventHistory.Add(string.Format("{0}:{1}", kind, string.IsNullOrEmpty(layerTarget) ? "Canvas" : layerTarget));
            return true;
        }

        public void DispatchKeyDown(string keyName)
        {
            if (_stateMachineRuntime == null)
            {
                RecordError("MISSING_STATE_MACHINE", string.Format("Cannot dispatch key '{0}': no active state machine.", keyName));
                return;
            }
            _stateMachineRuntime.OnKeyDown(keyName);
            _eventHistory.Add("Key:" + keyName);
        }

        public void DispatchTextInput(string text)
        {
            if (_stateMachineRuntime == null)
            {
                RecordError("MISSING_STATE_MACHINE", "Cannot dispatch text input: no active state machine.");
                return;
            }
            _stateMachineRuntime.OnTextInput(text);
            _eventHistory.Add("Text:" + text);
        }

        public void DispatchSemanticAction(string actionName, string targetLayer = null)
        {
            if (_stateMachineRuntime == null)
            {
                RecordError("MISSING_STATE_MACHINE", string.Format("Cannot dispatch semantic action '{0}': no active state machine.", actionName));
                return;
            }
            uint targetId = 0u;
            if (!string.IsNullOrEmpty(targetLayer))
            {
                LayerNode layer = FindLayerByIdOrName(targetLayer);
                if (layer != null) targetId = PropertyBinder.GetNumericNodeId(layer.Id);
            }
            _stateMachineRuntime.OnSemanticAction(actionName, targetId);
            _eventHistory.Add("Semantic:" + actionName);
        }

        public void SetViewportSize(double width, double height)
        {
            if (!double.IsNaN(width) && !double.IsInfinity(width) && width > 0.0)
                _viewportWidth = width;
            if (!double.IsNaN(height) && !double.IsInfinity(height) && height > 0.0)
                _viewportHeight = height;
        }

        public string GetCurrentState()
        {
            if (_stateMachineRuntime == null ||
                _stateMachineRuntime.Definition == null ||
                _stateMachineRuntime.Definition.Layers == null ||
                _stateMachineRuntime.LayerRuntimes == null ||
                _stateMachineRuntime.Definition.Layers.Count == 0 ||
                _stateMachineRuntime.LayerRuntimes.Count == 0)
            {
                return _activeClip != null ? _activeClip.Name : string.Empty;
            }

            var layerDef = _stateMachineRuntime.Definition.Layers[0];
            var layerRt = _stateMachineRuntime.LayerRuntimes[0];
            if (layerDef == null || layerDef.States == null || layerRt == null) return string.Empty;
            if (layerRt.CurrentState >= 0 && layerRt.CurrentState < layerDef.States.Count && layerDef.States[layerRt.CurrentState] != null)
            {
                return layerDef.States[layerRt.CurrentState].Name;
            }
            return string.Empty;
        }

        public IDictionary<string, object> GetInputs()
        {
            var dict = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            if (_stateMachineRuntime == null || _stateMachineRuntime.Definition == null) return dict;

            if (_stateMachineRuntime.Definition.Inputs != null)
            {
                for (int i = 0; i < _stateMachineRuntime.Definition.Inputs.Count; i++)
                {
                    MachineInput inp = _stateMachineRuntime.Definition.Inputs[i];
                    if (inp == null || inp.Kind == InputKind.Folder || string.IsNullOrEmpty(inp.Name)) continue;
                    if (inp.Kind == InputKind.Bool) dict[inp.Name] = inp.Value > 0.5;
                    else if (inp.Kind == InputKind.Trigger) dict[inp.Name] = inp.Fired;
                    else dict[inp.Name] = inp.Value;
                }
            }

            if (_stateMachineRuntime.Definition.ViewModelProperties != null && _stateMachineRuntime.ViewModel != null)
            {
                for (int i = 0; i < _stateMachineRuntime.Definition.ViewModelProperties.Count; i++)
                {
                    var prop = _stateMachineRuntime.Definition.ViewModelProperties[i];
                    if (prop == null || string.IsNullOrEmpty(prop.Name) || dict.ContainsKey(prop.Name)) continue;
                    if (prop.Kind == ViewModelPropertyKind.Text)
                    {
                        dict[prop.Name] = _stateMachineRuntime.ViewModel.GetText(prop.Name);
                    }
                    else if (prop.Kind == ViewModelPropertyKind.Boolean)
                    {
                        dict[prop.Name] = _stateMachineRuntime.ViewModel.GetBool(prop.Name);
                    }
                    else
                    {
                        double num;
                        bool fired;
                        if (_stateMachineRuntime.ViewModel.TryGetNumber(prop.Name, out num, out fired))
                        {
                            dict[prop.Name] = prop.Kind == ViewModelPropertyKind.Trigger ? (object)fired : num;
                        }
                    }
                }
            }
            return dict;
        }

        public IList<string> GetEventHistory()
        {
            var list = new List<string>(_eventHistory);
            if (_stateMachineRuntime != null && _stateMachineRuntime.ReportedEvents != null)
            {
                for (int i = 0; i < _stateMachineRuntime.ReportedEvents.Count; i++)
                {
                    string ev = _stateMachineRuntime.ReportedEvents[i];
                    if (!string.IsNullOrEmpty(ev)) list.Add(ev);
                }
            }
            return list;
        }

        public IList<string> GetRuntimeErrors()
        {
            return new List<string>(_runtimeErrors);
        }

        public BehaviourRuntimeSnapshot GetRuntimeSnapshot()
        {
            var snap = new BehaviourRuntimeSnapshot
            {
                PlaybackStatus = _isPlaying ? "Playing" : "Paused",
                CurrentTime = _currentTime,
                PlaybackSpeed = _playbackSpeed,
                ReducedMotion = _reducedMotion,
                ViewportWidth = _viewportWidth,
                ViewportHeight = _viewportHeight,
                RuntimeErrors = new List<string>(_runtimeErrors),
                ReportedEvents = new List<string>(GetEventHistory())
            };

            if (_stateMachineRuntime != null && _stateMachineRuntime.Definition != null)
            {
                snap.StateMachineName = _stateMachineRuntime.Definition.Name ?? "StateMachine";
                snap.IsFinished = _stateMachineRuntime.IsFinished;

                if (_stateMachineRuntime.Definition.Layers != null && _stateMachineRuntime.LayerRuntimes != null)
                {
                    for (int i = 0; i < _stateMachineRuntime.Definition.Layers.Count && i < _stateMachineRuntime.LayerRuntimes.Count; i++)
                    {
                        var layerDef = _stateMachineRuntime.Definition.Layers[i];
                        var layerRt = _stateMachineRuntime.LayerRuntimes[i];
                        if (layerDef == null || layerRt == null) continue;

                        string stateName = string.Empty;
                        if (layerDef.States != null && layerRt.CurrentState >= 0 && layerRt.CurrentState < layerDef.States.Count && layerDef.States[layerRt.CurrentState] != null)
                        {
                            stateName = layerDef.States[layerRt.CurrentState].Name;
                        }

                        string transText = string.Empty;
                        double transProgress = 0.0;
                        if (layerRt.ActiveTransition != null && layerDef.States != null)
                        {
                            string toName = (layerRt.ActiveTransition.ToState >= 0 && layerRt.ActiveTransition.ToState < layerDef.States.Count && layerDef.States[layerRt.ActiveTransition.ToState] != null)
                                ? layerDef.States[layerRt.ActiveTransition.ToState].Name : "?";
                            transText = string.Format("{0} -> {1}", stateName, toName);
                            transProgress = Math.Max(0.0, Math.Min(1.0, layerRt.ActiveTransition.Elapsed / Math.Max(0.001, layerRt.ActiveTransition.Duration)));
                        }

                        var layerSnap = new BehaviourLayerStateSnapshot
                        {
                            LayerIndex = i,
                            LayerName = layerDef.Name ?? ("Layer " + i),
                            ActiveState = stateName,
                            ActiveTransition = transText,
                            TransitionProgress = transProgress,
                            IsFinished = layerRt.IsFinished,
                            TimeInState = layerRt.TimeInCurrentState
                        };
                        snap.Layers.Add(layerSnap);

                        if (i == 0)
                        {
                            snap.ActiveState = stateName;
                            snap.ActiveTransition = transText;
                            snap.TransitionProgress = transProgress;
                        }
                    }
                }

                if (_stateMachineRuntime.Definition.Inputs != null)
                {
                    for (int i = 0; i < _stateMachineRuntime.Definition.Inputs.Count; i++)
                    {
                        var inp = _stateMachineRuntime.Definition.Inputs[i];
                        if (inp == null || inp.Kind == InputKind.Folder) continue;
                        object val = inp.Kind == InputKind.Bool
                            ? (object)(inp.Value > 0.5)
                            : inp.Kind == InputKind.Trigger
                                ? (object)inp.Fired
                                : (object)inp.Value;
                        snap.Inputs.Add(new BehaviourInputSnapshot
                        {
                            Name = inp.Name,
                            Kind = inp.Kind.ToString(),
                            Value = val,
                            IsViewModel = false
                        });
                    }
                }

                if (_stateMachineRuntime.Definition.ViewModelProperties != null && _stateMachineRuntime.ViewModel != null)
                {
                    for (int i = 0; i < _stateMachineRuntime.Definition.ViewModelProperties.Count; i++)
                    {
                        var prop = _stateMachineRuntime.Definition.ViewModelProperties[i];
                        if (prop == null || string.IsNullOrEmpty(prop.Name)) continue;
                        bool existsInInputs = snap.Inputs.Any(x => string.Equals(x.Name, prop.Name, StringComparison.OrdinalIgnoreCase));
                        if (existsInInputs) continue;

                        object val = string.Empty;
                        if (prop.Kind == ViewModelPropertyKind.Text) val = _stateMachineRuntime.ViewModel.GetText(prop.Name);
                        else if (prop.Kind == ViewModelPropertyKind.Boolean) val = _stateMachineRuntime.ViewModel.GetBool(prop.Name);
                        else
                        {
                            double num;
                            bool fired;
                            _stateMachineRuntime.ViewModel.TryGetNumber(prop.Name, out num, out fired);
                            val = prop.Kind == ViewModelPropertyKind.Trigger ? (object)fired : num;
                        }
                        snap.Inputs.Add(new BehaviourInputSnapshot
                        {
                            Name = prop.Name,
                            Kind = prop.Kind.ToString(),
                            Value = val,
                            IsViewModel = true
                        });
                    }
                }
            }
            else if (_activeClip != null)
            {
                snap.StateMachineName = "Clip Playback";
                snap.ActiveState = _activeClip.Name;
                snap.IsFinished = _clipCompletedNotified;
            }

            return snap;
        }

        private LayerNode FindLayerByIdOrName(string target)
        {
            if (_document == null || string.IsNullOrEmpty(target)) return null;
            var page = _document.GetActivePage();
            if (page == null) return null;
            var all = page.GetAllLayersFlat();
            foreach (var layer in all)
            {
                if (layer != null && string.Equals(layer.Id, target, StringComparison.OrdinalIgnoreCase))
                    return layer;
            }
            foreach (var layer in all)
            {
                if (layer != null && string.Equals(layer.Name, target, StringComparison.OrdinalIgnoreCase))
                    return layer;
            }
            return null;
        }

        private void RecordError(string code, string message)
        {
            _runtimeErrors.Add(string.Format("[{0}] {1}", code, message));
            if (RuntimeDiagnostic != null)
            {
                RuntimeDiagnostic(this, new StateMachineDiagnosticEventArgs(code, message, null, true));
            }
        }

        private void RestoreAllRestPoses()
        {
            if (_document == null) return;
            var page = _document.GetActivePage();
            if (page == null || page.Layers == null) return;
            var layers = page.GetAllLayersFlat();
            ConstraintsEngine.ForgetSolvedTransforms(layers);
            foreach (var layer in layers)
            {
                if (layer == null) continue;
                if (layer.RenderTransform == null) layer.RenderTransform = new RenderTransform();
                layer.RenderTransform.Reset();

                LayerRestSnapshot rest;
                if (!string.IsNullOrEmpty(layer.Id) && _restPoseByLayerId.TryGetValue(layer.Id, out rest) && rest != null)
                {
                    layer.Opacity = rest.Opacity;
                    layer.CornerRadius = rest.CornerRadius;
                    layer.CornerRadiusTopLeft = rest.CornerRadiusTopLeft;
                    layer.CornerRadiusTopRight = rest.CornerRadiusTopRight;
                    layer.CornerRadiusBottomRight = rest.CornerRadiusBottomRight;
                    layer.CornerRadiusBottomLeft = rest.CornerRadiusBottomLeft;
                    if (rest.Geometry != null) layer.Geometry = rest.Geometry.Clone();
                    if (rest.HasStroke && layer.Strokes != null && layer.Strokes.Count > 0 && layer.Strokes[0] != null)
                    {
                        var st = layer.Strokes[0];
                        st.Width = rest.StrokeWidth;
                        st.TrimStart = rest.StrokeTrimStart;
                        st.TrimEnd = rest.StrokeTrimEnd;
                        st.TrimOffset = rest.StrokeTrimOffset;
                        st.TaperStart = rest.StrokeTaperStart;
                        st.TaperEnd = rest.StrokeTaperEnd;
                    }
                }
                else if (layer.Type == ElementType.Path)
                {
                    VectorGeometry restGeometry;
                    if (_restGeometryById.TryGetValue(PropertyBinder.GetNumericNodeId(layer.Id), out restGeometry) && restGeometry != null)
                        layer.Geometry = restGeometry.Clone();
                }
            }
        }

        public void Update(double dt, RenderPose outPose)
        {
            if (double.IsNaN(dt) || double.IsInfinity(dt) || dt < 0.0) dt = 0.0;
            double effectiveDt = dt * _playbackSpeed;
            _currentTime += effectiveDt;

            if (outPose == null) outPose = _scratchPose;
            outPose.Clear();
            outPose.Timestamp = _currentTime;

            var poseMap = new Dictionary<uint, Dictionary<ushort, double>>();
            var geometryPose = new Dictionary<uint, VectorGeometry>();

            // 1. Evaluate StateMachine if configured
            if (_stateMachineRuntime != null &&
                _stateMachineRuntime.Definition != null &&
                _stateMachineRuntime.Definition.Layers != null &&
                _stateMachineRuntime.Definition.Layers.Count > 0)
            {
                _stateMachineRuntime.ReducedMotion = _reducedMotion;
                _stateMachineRuntime.Update(effectiveDt, poseMap, geometryPose);

                // Keep the manifest-selected default clip visible while a state machine is
                // in an entry/empty state.
                if (poseMap.Count == 0 && geometryPose.Count == 0 && _activeClip != null && _clipInstance != null)
                {
                    bool completed = _clipInstance.Advance(effectiveDt, _activeClip.GetNormalizedWorkAreaStart(), _activeClip.GetNormalizedWorkAreaEnd(), _activeClip.LoopMode);
                    _activeClip.SampleToPose(_clipInstance.Time, poseMap, geometryPose);
                    if (completed && _activeClip.LoopMode == LoopMode.OneShot && !_clipCompletedNotified && effectiveDt > 0.0)
                    {
                        _clipCompletedNotified = true;
                        if (AnimationLifecycle != null)
                            AnimationLifecycle(this, new StateMachineAnimationEventArgs(0, _activeClip.Name, _activeClip.Name, AnimationLifecycleKind.Completed));
                    }
                }

                // Check for state changes to fire StateChanged event (including initial Entry or multi-step transitions)
                if (_stateMachineRuntime.LayerRuntimes != null && _stateMachineRuntime.LayerRuntimes.Count > 0)
                {
                    int curState = _stateMachineRuntime.LayerRuntimes[0].CurrentState;
                    if (curState != _lastReportedState && curState >= 0)
                    {
                        _lastReportedState = curState;
                        var layerDef = _stateMachineRuntime.Definition.Layers[0];
                        if (layerDef.States != null && curState < layerDef.States.Count && layerDef.States[curState] != null)
                        {
                            string stateName = layerDef.States[curState].Name;
                            if (StateChanged != null)
                            {
                                StateChanged(this, stateName);
                            }
                        }
                    }
                }
            }
            // 2. Otherwise evaluate active Clip if present
            else if (_activeClip != null && _clipInstance != null)
            {
                bool completed = _clipInstance.Advance(effectiveDt, _activeClip.GetNormalizedWorkAreaStart(), _activeClip.GetNormalizedWorkAreaEnd(), _activeClip.LoopMode);
                _activeClip.SampleToPose(_clipInstance.Time, poseMap, geometryPose);
                if (completed && _activeClip.LoopMode == LoopMode.OneShot && !_clipCompletedNotified && effectiveDt > 0.0)
                {
                    _clipCompletedNotified = true;
                    if (AnimationLifecycle != null)
                        AnimationLifecycle(this, new StateMachineAnimationEventArgs(0, _activeClip.Name, _activeClip.Name, AnimationLifecycleKind.Completed));
                }
            }

            // Restore baselines before applying this frame so switching clips, leaving
            // a state with no track, or seeking before its first key cannot retain stale values.
            if (_document != null)
            {
                var page = _document.GetActivePage();
                if (page != null && page.Layers != null)
                {
                    RestoreAllRestPoses();
                    var layers = page.GetAllLayersFlat();
                    foreach (var layer in layers)
                    {
                        if (layer == null || layer.Type != ElementType.Path) continue;
                        VectorGeometry geometry;
                        if (geometryPose.TryGetValue(PropertyBinder.GetNumericNodeId(layer.Id), out geometry) && geometry != null)
                            layer.Geometry = geometry.Clone();
                    }
                    if (poseMap.Count > 0) PropertyBinder.ApplyPoseToLayers(layers, poseMap);
                }
            }

            // Apply pointer-aligned state-machine targets
            if (_document != null && _stateMachineRuntime != null &&
                _stateMachineRuntime.PointerAlignmentTargets != null &&
                _stateMachineRuntime.PointerAlignmentTargets.Count > 0)
            {
                var page = _document.GetActivePage();
                if (page != null)
                {
                    var layersById = new Dictionary<uint, LayerNode>();
                    foreach (var candidate in page.GetAllLayersFlat())
                    {
                        if (candidate != null)
                            layersById[PropertyBinder.GetNumericNodeId(candidate.Id)] = candidate;
                    }
                    foreach (var target in _stateMachineRuntime.PointerAlignmentTargets)
                    {
                        LayerNode layer;
                        if (!layersById.TryGetValue(target.Key, out layer) || layer == null || layer.Type == ElementType.Frame) continue;
                        if (layer.RenderTransform == null) layer.RenderTransform = new RenderTransform();
                        System.Windows.Point center = ConstraintsEngine.ClampPointerCenter(page, layer, target.Value);
                        layer.RenderTransform.TranslationX = center.X - layer.X - layer.Width * 0.5;
                        layer.RenderTransform.TranslationY = center.Y - layer.Y - layer.Height * 0.5;
                    }
                }
            }

            // Solve procedural rigging constraints if present
            if (_document != null)
            {
                var page = _document.GetActivePage();
                if (page != null)
                {
                    ConstraintsEngine.Solve(page);
                }
            }

            // 4. Hierarchical matrix composition
            if (_document != null)
            {
                var page = _document.GetActivePage();
                if (page != null && page.Layers != null)
                {
                    for (int i = 0; i < page.Layers.Count; i++)
                    {
                        ComputeWorldMatricesRecursive(page.Layers[i], Matrix3x2.Identity, 1.0, outPose);
                    }
                }
            }
        }

        private void ComputeWorldMatricesRecursive(
            LayerNode layer,
            Matrix3x2 parentWorldMatrix,
            double parentOpacity,
            RenderPose outPose)
        {
            if (layer == null) return;

            Matrix3x2 localMatrix = CalculateLocalMatrix(layer);
            Matrix3x2 worldMatrix = Matrix3x2.Multiply(localMatrix, parentWorldMatrix);
            double worldOpacity = parentOpacity * Math.Max(0.0, Math.Min(1.0, layer.Opacity));

            string layerId = !string.IsNullOrEmpty(layer.Id) ? layer.Id : Guid.NewGuid().ToString("N");
            outPose.LayerWorldMatrices[layerId] = worldMatrix;
            outPose.LayerOpacities[layerId] = worldOpacity;
            if (layer.RenderTransform != null)
            {
                outPose.LocalTransforms[layerId] = layer.RenderTransform.Clone();
            }
            if (layer.Geometry != null)
                outPose.LayerGeometries[layerId] = layer.Geometry.Clone();

            if (layer.Children != null && layer.Children.Count > 0)
            {
                for (int i = 0; i < layer.Children.Count; i++)
                {
                    ComputeWorldMatricesRecursive(layer.Children[i], worldMatrix, worldOpacity, outPose);
                }
            }
        }

        public static Matrix3x2 CalculateLocalMatrix(LayerNode layer)
        {
            if (layer == null) return Matrix3x2.Identity;

            double lx = (double.IsNaN(layer.X) || double.IsInfinity(layer.X)) ? 0.0 : layer.X;
            double ly = (double.IsNaN(layer.Y) || double.IsInfinity(layer.Y)) ? 0.0 : layer.Y;
            double lw = Math.Max(1.0, (double.IsNaN(layer.Width) || double.IsInfinity(layer.Width)) ? 1.0 : layer.Width);
            double lh = Math.Max(1.0, (double.IsNaN(layer.Height) || double.IsInfinity(layer.Height)) ? 1.0 : layer.Height);

            var mat = Matrix3x2.CreateTranslation(lx, ly);

            if (Math.Abs(layer.Rotation) > 1e-6)
            {
                mat = Matrix3x2.Multiply(mat, Matrix3x2.CreateRotationDegrees(layer.Rotation, lx + lw * 0.5, ly + lh * 0.5));
            }
            if (Math.Abs(layer.ScaleX - 1.0) > 1e-6 || Math.Abs(layer.ScaleY - 1.0) > 1e-6)
            {
                mat = Matrix3x2.Multiply(mat, Matrix3x2.CreateScale(layer.ScaleX, layer.ScaleY, lx + lw * 0.5, ly + lh * 0.5));
            }

            if (layer.RenderTransform != null && !layer.RenderTransform.IsIdentity)
            {
                var rt = layer.RenderTransform;
                double ox = (double.IsNaN(rt.OriginX) || double.IsInfinity(rt.OriginX)) ? 0.5 : rt.OriginX;
                double oy = (double.IsNaN(rt.OriginY) || double.IsInfinity(rt.OriginY)) ? 0.5 : rt.OriginY;
                double pivotX = lx + ox * lw;
                double pivotY = ly + oy * lh;

                var rtMat = Matrix3x2.CreateTranslation(-pivotX, -pivotY);

                if (Math.Abs(rt.SkewX) > 1e-6 || Math.Abs(rt.SkewY) > 1e-6)
                {
                    double tanX = Math.Tan(rt.SkewX * Math.PI / 180.0);
                    double tanY = Math.Tan(rt.SkewY * Math.PI / 180.0);
                    rtMat = Matrix3x2.Multiply(rtMat, new Matrix3x2(1.0, tanY, tanX, 1.0, 0.0, 0.0));
                }

                double sx = (double.IsNaN(rt.ScaleX) || double.IsInfinity(rt.ScaleX)) ? 1.0 : rt.ScaleX;
                double sy = (double.IsNaN(rt.ScaleY) || double.IsInfinity(rt.ScaleY)) ? 1.0 : rt.ScaleY;
                if (Math.Abs(sx - 1.0) > 1e-6 || Math.Abs(sy - 1.0) > 1e-6)
                {
                    rtMat = Matrix3x2.Multiply(rtMat, Matrix3x2.CreateScale(sx, sy));
                }

                if (Math.Abs(rt.Rotation) > 1e-6)
                {
                    rtMat = Matrix3x2.Multiply(rtMat, Matrix3x2.CreateRotationDegrees(rt.Rotation));
                }

                double tx = (double.IsNaN(rt.TranslationX) || double.IsInfinity(rt.TranslationX)) ? 0.0 : rt.TranslationX;
                double ty = (double.IsNaN(rt.TranslationY) || double.IsInfinity(rt.TranslationY)) ? 0.0 : rt.TranslationY;
                rtMat = Matrix3x2.Multiply(rtMat, Matrix3x2.CreateTranslation(pivotX + tx, pivotY + ty));

                mat = Matrix3x2.Multiply(mat, rtMat);
            }

            return mat;
        }
    }
}
