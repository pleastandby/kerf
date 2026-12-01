using System;
using System.Collections.Generic;
using System.Windows;
using Kerf.Engine.Animation;
using Kerf.Model;
using Kerf.Runtime;
using Point = System.Windows.Point;

namespace Kerf.Engine.BehaviourLab
{
    public class BehaviourSession
    {
        private readonly KerfRuntime _runtime;
        private readonly InteractiveEventDispatcher _dispatcher;
        private readonly BehaviourRecorder _recorder;
        private readonly RenderPose _lastPose = new RenderPose();
        private string _baselineDocJson;
        private TestConfiguration _activeConfiguration;
        private int _currentEntryIndex = -1;
        private RuntimeExecutionSource _sourceKind = RuntimeExecutionSource.EditorPreview;
        private string _sourcePath = string.Empty;

        public event EventHandler StateUpdated;
        public event EventHandler<int> ReplayCursorChanged;

        public KerfRuntime Runtime
        {
            get { return _runtime; }
        }

        public InteractiveEventDispatcher Dispatcher
        {
            get { return _dispatcher; }
        }

        public BehaviourRecorder Recorder
        {
            get { return _recorder; }
        }

        public RenderPose LastPose
        {
            get { return _lastPose; }
        }

        public TestConfiguration ActiveConfiguration
        {
            get { return _activeConfiguration; }
        }

        public int CurrentEntryIndex
        {
            get { return _currentEntryIndex; }
        }

        public RuntimeExecutionSource SourceKind
        {
            get { return _sourceKind; }
        }

        public string SourcePath
        {
            get { return _sourcePath; }
        }

        public BehaviourSession()
        {
            _runtime = new KerfRuntime();
            _dispatcher = new InteractiveEventDispatcher();
            _recorder = new BehaviourRecorder();
            _activeConfiguration = new TestConfiguration();
        }

        public void LoadDocument(
            KerfDocument doc,
            TestConfiguration config = null,
            RuntimeExecutionSource sourceKind = RuntimeExecutionSource.EditorPreview,
            string sourcePath = null)
        {
            if (doc == null) throw new ArgumentNullException("doc");
            _sourceKind = sourceKind;
            _sourcePath = sourcePath ?? string.Empty;
            _activeConfiguration = config != null ? config.Clone() : new TestConfiguration();

            _baselineDocJson = DocumentMigrations.SerializeToCanonicalJson(doc);
            ResetInternal(true);
        }

        public void LoadFile(string filePath, TestConfiguration config = null)
        {
            if (string.IsNullOrEmpty(filePath)) throw new ArgumentNullException("filePath");
            string ext = System.IO.Path.GetExtension(filePath);
            RuntimeExecutionSource source = string.Equals(ext, ".kfx", StringComparison.OrdinalIgnoreCase)
                ? RuntimeExecutionSource.ExportedKfxPackage
                : RuntimeExecutionSource.ExportedKerfFile;

            KerfDocument doc = Kerf.IO.StorageManager.LoadDocument(filePath);
            LoadDocument(doc, config, source, filePath);
        }

        public void Reset()
        {
            ResetInternal(true);
        }

        private void ResetInternal(bool clearHistory)
        {
            _recorder.Detach();
            _dispatcher.Reset();

            if (!string.IsNullOrEmpty(_baselineDocJson))
            {
                KerfDocument freshDoc = DocumentMigrations.LoadAndMigrate(_baselineDocJson);
                _runtime.LoadDocument(freshDoc);
            }

            ApplyConfiguration(_activeConfiguration);

            if (clearHistory)
            {
                _recorder.Clear();
                _currentEntryIndex = -1;
            }

            _recorder.Attach(_runtime);

            if (clearHistory)
            {
                _recorder.RecordCustomEntry(
                    ExecutionEventKind.SimulationReset,
                    "Session",
                    "Reset",
                    string.Format("Initialized '{0}'", _runtime.GetCurrentState()));
                _currentEntryIndex = _recorder.Entries.Count - 1;
            }

            _runtime.Update(0.0, _lastPose);
            NotifyStateUpdated();
        }

        public void ApplyConfiguration(TestConfiguration config)
        {
            if (config == null) return;
            _activeConfiguration = config.Clone();
            _runtime.PlaybackSpeed = config.PlaybackSpeed > 0.0 ? config.PlaybackSpeed : 1.0;
            _runtime.ReducedMotion = config.ReducedMotion;
            if (config.ViewportWidth > 0.0 && config.ViewportHeight > 0.0)
            {
                _runtime.SetViewportSize(config.ViewportWidth, config.ViewportHeight);
            }
            if (!string.IsNullOrEmpty(config.StartingStateName) && _runtime.StateMachine != null)
            {
                string err;
                _runtime.StateMachine.TrySetCurrentStateByName(config.StartingStateName, out err);
            }
            if (config.InitialInputs != null)
            {
                foreach (var kvp in config.InitialInputs)
                {
                    _runtime.SetInput(kvp.Key, kvp.Value);
                }
            }
        }

        public void Start()
        {
            _recorder.RecordCommand(new RecordedCommand { Kind = RecordedCommandKind.Resume });
            _runtime.Start();
            _recorder.RecordCustomEntry(ExecutionEventKind.SimulationStarted, "Session", "Start", "Simulation started");
            _currentEntryIndex = _recorder.Entries.Count - 1;
            _runtime.Update(0.0, _lastPose);
            NotifyStateUpdated();
        }

        public void Pause()
        {
            _recorder.RecordCommand(new RecordedCommand { Kind = RecordedCommandKind.Pause });
            _runtime.Pause();
            _recorder.RecordCustomEntry(ExecutionEventKind.SimulationPaused, "Session", "Pause", "Simulation paused");
            _currentEntryIndex = _recorder.Entries.Count - 1;
            NotifyStateUpdated();
        }

        public void Resume()
        {
            _recorder.RecordCommand(new RecordedCommand { Kind = RecordedCommandKind.Resume });
            _runtime.Resume();
            _recorder.RecordCustomEntry(ExecutionEventKind.SimulationResumed, "Session", "Resume", "Simulation resumed");
            _currentEntryIndex = _recorder.Entries.Count - 1;
            NotifyStateUpdated();
        }

        public void RestartAnimation()
        {
            _recorder.RecordCommand(new RecordedCommand { Kind = RecordedCommandKind.RestartAnimation });
            _runtime.RestartAnimation();
            _recorder.RecordCustomEntry(ExecutionEventKind.AnimationStarted, "Session", "RestartAnimation", "Restarted active animation");
            _currentEntryIndex = _recorder.Entries.Count - 1;
            _runtime.Update(0.0, _lastPose);
            NotifyStateUpdated();
        }

        public void Step(double dt)
        {
            if (double.IsNaN(dt) || double.IsInfinity(dt) || dt < 0.0) dt = 0.0;
            _recorder.AdvanceTick(dt);
            _runtime.Update(dt, _lastPose);
            if (_recorder.Entries.Count > 0 && !_recorder.IsReplaying)
            {
                _currentEntryIndex = _recorder.Entries.Count - 1;
            }
            NotifyStateUpdated();
        }

        public bool SetInput(string name, object value)
        {
            _recorder.RecordCommand(new RecordedCommand
            {
                Kind = RecordedCommandKind.SetInput,
                Target = name,
                Value = value
            });
            bool ok = _runtime.SetInput(name, value);
            _runtime.Update(0.0, _lastPose);
            if (_recorder.Entries.Count > 0 && !_recorder.IsReplaying)
            {
                _currentEntryIndex = _recorder.Entries.Count - 1;
            }
            NotifyStateUpdated();
            return ok;
        }

        public bool TriggerEvent(string name)
        {
            _recorder.RecordCommand(new RecordedCommand
            {
                Kind = RecordedCommandKind.TriggerEvent,
                Target = name
            });
            bool ok = _runtime.TriggerEvent(name);
            _runtime.Update(0.0, _lastPose);
            if (_recorder.Entries.Count > 0 && !_recorder.IsReplaying)
            {
                _currentEntryIndex = _recorder.Entries.Count - 1;
            }
            NotifyStateUpdated();
            return ok;
        }

        public void DispatchCanvasPointerDown(RetainedSceneGraph sceneGraph, Point canvasPt)
        {
            _recorder.RecordCommand(new RecordedCommand
            {
                Kind = RecordedCommandKind.PointerEvent,
                PointerKind = PointerEventKind.PointerDown,
                CanvasPoint = canvasPt
            });
            var page = _runtime.Document != null ? _runtime.Document.GetActivePage() : null;
            _dispatcher.OnPointerDown(_runtime.StateMachine, sceneGraph, canvasPt, page);
            _runtime.Update(0.0, _lastPose);
            if (_recorder.Entries.Count > 0 && !_recorder.IsReplaying) _currentEntryIndex = _recorder.Entries.Count - 1;
            NotifyStateUpdated();
        }

        public void DispatchCanvasPointerMove(RetainedSceneGraph sceneGraph, Point canvasPt)
        {
            _recorder.RecordCommand(new RecordedCommand
            {
                Kind = RecordedCommandKind.PointerEvent,
                PointerKind = PointerEventKind.PointerMove,
                CanvasPoint = canvasPt
            });
            var page = _runtime.Document != null ? _runtime.Document.GetActivePage() : null;
            _dispatcher.OnPointerMove(_runtime.StateMachine, sceneGraph, canvasPt, page);
            _runtime.Update(0.0, _lastPose);
            if (_recorder.Entries.Count > 0 && !_recorder.IsReplaying) _currentEntryIndex = _recorder.Entries.Count - 1;
            NotifyStateUpdated();
        }

        public void DispatchCanvasPointerUp(RetainedSceneGraph sceneGraph, Point canvasPt)
        {
            _recorder.RecordCommand(new RecordedCommand
            {
                Kind = RecordedCommandKind.PointerEvent,
                PointerKind = PointerEventKind.PointerUp,
                CanvasPoint = canvasPt
            });
            var page = _runtime.Document != null ? _runtime.Document.GetActivePage() : null;
            _dispatcher.OnPointerUp(_runtime.StateMachine, sceneGraph, canvasPt, page);
            _runtime.Update(0.0, _lastPose);
            if (_recorder.Entries.Count > 0 && !_recorder.IsReplaying) _currentEntryIndex = _recorder.Entries.Count - 1;
            NotifyStateUpdated();
        }

        public void DispatchCanvasPointerLeave()
        {
            _recorder.RecordCommand(new RecordedCommand
            {
                Kind = RecordedCommandKind.PointerEvent,
                PointerKind = PointerEventKind.PointerExit
            });
            _dispatcher.OnPointerLeave(_runtime.StateMachine);
            _runtime.Update(0.0, _lastPose);
            if (_recorder.Entries.Count > 0 && !_recorder.IsReplaying) _currentEntryIndex = _recorder.Entries.Count - 1;
            NotifyStateUpdated();
        }

        public bool DispatchLayerPointerEvent(string layerTarget, PointerEventKind kind, Point? canvasPt = null)
        {
            _recorder.RecordCommand(new RecordedCommand
            {
                Kind = RecordedCommandKind.PointerEvent,
                Target = layerTarget ?? string.Empty,
                PointerKind = kind,
                CanvasPoint = canvasPt
            });
            bool ok = _runtime.DispatchPointerEvent(layerTarget, kind, canvasPt);
            _runtime.Update(0.0, _lastPose);
            if (_recorder.Entries.Count > 0 && !_recorder.IsReplaying) _currentEntryIndex = _recorder.Entries.Count - 1;
            NotifyStateUpdated();
            return ok;
        }

        public void DispatchKeyDown(string keyName)
        {
            _recorder.RecordCommand(new RecordedCommand
            {
                Kind = RecordedCommandKind.KeyInput,
                Target = keyName
            });
            _runtime.DispatchKeyDown(keyName);
            _runtime.Update(0.0, _lastPose);
            if (_recorder.Entries.Count > 0 && !_recorder.IsReplaying) _currentEntryIndex = _recorder.Entries.Count - 1;
            NotifyStateUpdated();
        }

        public void DispatchTextInput(string text)
        {
            _recorder.RecordCommand(new RecordedCommand
            {
                Kind = RecordedCommandKind.TextInput,
                Target = text
            });
            _runtime.DispatchTextInput(text);
            _runtime.Update(0.0, _lastPose);
            if (_recorder.Entries.Count > 0 && !_recorder.IsReplaying) _currentEntryIndex = _recorder.Entries.Count - 1;
            NotifyStateUpdated();
        }

        public void DispatchSemanticAction(string actionName, string targetLayer = null)
        {
            _recorder.RecordCommand(new RecordedCommand
            {
                Kind = RecordedCommandKind.SemanticAction,
                Target = actionName,
                Value = targetLayer
            });
            _runtime.DispatchSemanticAction(actionName, targetLayer);
            _runtime.Update(0.0, _lastPose);
            if (_recorder.Entries.Count > 0 && !_recorder.IsReplaying) _currentEntryIndex = _recorder.Entries.Count - 1;
            NotifyStateUpdated();
        }

        public void SetPlaybackSpeed(double speed)
        {
            _recorder.RecordCommand(new RecordedCommand
            {
                Kind = RecordedCommandKind.SetPlaybackSpeed,
                DtSeconds = speed
            });
            _runtime.PlaybackSpeed = speed;
            NotifyStateUpdated();
        }

        public void SetReducedMotion(bool reducedMotion)
        {
            _recorder.RecordCommand(new RecordedCommand
            {
                Kind = RecordedCommandKind.SetReducedMotion,
                BoolFlag = reducedMotion
            });
            _runtime.ReducedMotion = reducedMotion;
            NotifyStateUpdated();
        }

        public void SetViewportSize(double width, double height)
        {
            _recorder.RecordCommand(new RecordedCommand
            {
                Kind = RecordedCommandKind.SetViewportSize,
                DtSeconds = width,
                SecondaryValue = height
            });
            _runtime.SetViewportSize(width, height);
            NotifyStateUpdated();
        }

        /// <summary>
        /// Deterministic event-log time-travel: resets the runtime to the exact initial baseline
        /// and replays recorded commands up to the command associated with entryIndex.
        /// </summary>
        public bool SeekToEntryIndex(int entryIndex)
        {
            if (_recorder.Entries == null || _recorder.Entries.Count == 0) return false;
            if (entryIndex < 0) entryIndex = 0;
            if (entryIndex >= _recorder.Entries.Count) entryIndex = _recorder.Entries.Count - 1;

            int targetCommandIndex = _recorder.Entries[entryIndex].CommandIndex;

            _recorder.IsReplaying = true;
            try
            {
                ResetInternal(false);
                _runtime.Pause();

                var commands = _recorder.Commands;
                for (int i = 0; i < commands.Count && i <= targetCommandIndex; i++)
                {
                    ExecuteRecordedCommand(commands[i]);
                }

                _currentEntryIndex = entryIndex;
            }
            finally
            {
                _recorder.IsReplaying = false;
            }

            if (ReplayCursorChanged != null) ReplayCursorChanged(this, _currentEntryIndex);
            NotifyStateUpdated();
            return true;
        }

        public bool StepBackward()
        {
            if (_recorder.Entries == null || _recorder.Entries.Count == 0) return false;
            int target = _currentEntryIndex <= 0 ? 0 : _currentEntryIndex - 1;
            return SeekToEntryIndex(target);
        }

        public bool StepForward()
        {
            if (_recorder.Entries == null || _recorder.Entries.Count == 0) return false;
            int target = _currentEntryIndex < 0 ? 0 : Math.Min(_recorder.Entries.Count - 1, _currentEntryIndex + 1);
            return SeekToEntryIndex(target);
        }

        public bool ReplayFromStart()
        {
            if (_recorder.Entries == null || _recorder.Entries.Count == 0)
            {
                Reset();
                return false;
            }
            return SeekToEntryIndex(_recorder.Entries.Count - 1);
        }

        private void ExecuteRecordedCommand(RecordedCommand cmd)
        {
            if (cmd == null) return;
            var page = _runtime.Document != null ? _runtime.Document.GetActivePage() : null;
            switch (cmd.Kind)
            {
                case RecordedCommandKind.Step:
                    _runtime.Update(cmd.DtSeconds, _lastPose);
                    break;
                case RecordedCommandKind.SetInput:
                    _runtime.SetInput(cmd.Target, cmd.Value);
                    _runtime.Update(0.0, _lastPose);
                    break;
                case RecordedCommandKind.TriggerEvent:
                    _runtime.TriggerEvent(cmd.Target);
                    _runtime.Update(0.0, _lastPose);
                    break;
                case RecordedCommandKind.PointerEvent:
                    if (!string.IsNullOrEmpty(cmd.Target))
                    {
                        _runtime.DispatchPointerEvent(cmd.Target, cmd.PointerKind, cmd.CanvasPoint);
                    }
                    else if (cmd.CanvasPoint.HasValue)
                    {
                        if (cmd.PointerKind == PointerEventKind.PointerDown || cmd.PointerKind == PointerEventKind.Down)
                            _dispatcher.OnPointerDown(_runtime.StateMachine, null, cmd.CanvasPoint.Value, page);
                        else if (cmd.PointerKind == PointerEventKind.PointerMove || cmd.PointerKind == PointerEventKind.Move)
                            _dispatcher.OnPointerMove(_runtime.StateMachine, null, cmd.CanvasPoint.Value, page);
                        else if (cmd.PointerKind == PointerEventKind.PointerUp || cmd.PointerKind == PointerEventKind.Up)
                            _dispatcher.OnPointerUp(_runtime.StateMachine, null, cmd.CanvasPoint.Value, page);
                    }
                    else if (cmd.PointerKind == PointerEventKind.PointerExit)
                    {
                        _dispatcher.OnPointerLeave(_runtime.StateMachine);
                    }
                    _runtime.Update(0.0, _lastPose);
                    break;
                case RecordedCommandKind.KeyInput:
                    _runtime.DispatchKeyDown(cmd.Target);
                    _runtime.Update(0.0, _lastPose);
                    break;
                case RecordedCommandKind.TextInput:
                    _runtime.DispatchTextInput(cmd.Target);
                    _runtime.Update(0.0, _lastPose);
                    break;
                case RecordedCommandKind.SemanticAction:
                    _runtime.DispatchSemanticAction(cmd.Target, cmd.Value != null ? cmd.Value.ToString() : null);
                    _runtime.Update(0.0, _lastPose);
                    break;
                case RecordedCommandKind.SetPlaybackSpeed:
                    _runtime.PlaybackSpeed = cmd.DtSeconds;
                    break;
                case RecordedCommandKind.SetReducedMotion:
                    _runtime.ReducedMotion = cmd.BoolFlag;
                    break;
                case RecordedCommandKind.SetViewportSize:
                    _runtime.SetViewportSize(cmd.DtSeconds, cmd.SecondaryValue);
                    break;
                case RecordedCommandKind.RestartAnimation:
                    _runtime.RestartAnimation();
                    _runtime.Update(0.0, _lastPose);
                    break;
                case RecordedCommandKind.Pause:
                    _runtime.Pause();
                    break;
                case RecordedCommandKind.Resume:
                    _runtime.Resume();
                    break;
            }
        }

        private void NotifyStateUpdated()
        {
            if (StateUpdated != null) StateUpdated(this, EventArgs.Empty);
        }
    }
}
