using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using Kerf.Engine.Animation;
using Kerf.Model;
using Kerf.Runtime;
using Point = System.Windows.Point;

namespace Kerf.Engine.BehaviourLab
{
    public enum RecordedCommandKind
    {
        Step = 0,
        SetInput = 1,
        TriggerEvent = 2,
        PointerEvent = 3,
        KeyInput = 4,
        TextInput = 5,
        SemanticAction = 6,
        SetPlaybackSpeed = 7,
        SetReducedMotion = 8,
        RestartAnimation = 9,
        Pause = 10,
        Resume = 11,
        SetViewportSize = 12
    }

    public class RecordedCommand
    {
        public int CommandIndex { get; set; }
        public int LogicalTick { get; set; }
        public double DtSeconds { get; set; }
        public RecordedCommandKind Kind { get; set; }
        public string Target { get; set; }
        public PointerEventKind PointerKind { get; set; }
        public Point? CanvasPoint { get; set; }
        public object Value { get; set; }
        public double SecondaryValue { get; set; }
        public bool BoolFlag { get; set; }

        public RecordedCommand()
        {
            Target = string.Empty;
            PointerKind = PointerEventKind.None;
        }
    }

    public class BehaviourRecorder
    {
        private readonly List<ExecutionRecordEntry> _entries = new List<ExecutionRecordEntry>();
        private readonly List<RecordedCommand> _commands = new List<RecordedCommand>();
        private KerfRuntime _attachedRuntime;
        private StateMachineRuntime _attachedSm;
        private int _logicalTick = 0;
        private int _maxEntries = 5000;
        private bool _isRecording = true;
        private bool _isReplaying = false;
        private bool _recordTickSteps = false;

        public event EventHandler<ExecutionRecordEntry> EntryRecorded;
        public event EventHandler HistoryCleared;

        public bool IsRecording
        {
            get { return _isRecording; }
            set { _isRecording = value; }
        }

        public bool IsReplaying
        {
            get { return _isReplaying; }
            internal set { _isReplaying = value; }
        }

        public bool RecordTickSteps
        {
            get { return _recordTickSteps; }
            set { _recordTickSteps = value; }
        }

        public int MaxEntries
        {
            get { return _maxEntries; }
            set { _maxEntries = Math.Max(100, value); }
        }

        public int LogicalTick
        {
            get { return _logicalTick; }
        }

        public IList<ExecutionRecordEntry> Entries
        {
            get { return _entries; }
        }

        public IList<RecordedCommand> Commands
        {
            get { return _commands; }
        }

        public void Attach(KerfRuntime runtime)
        {
            Detach();
            _attachedRuntime = runtime;
            if (_attachedRuntime == null) return;

            _attachedRuntime.RuntimeDiagnostic += OnRuntimeDiagnostic;
            _attachedRuntime.AnimationLifecycle += OnRuntimeAnimationLifecycle;

            _attachedSm = _attachedRuntime.StateMachine;
            if (_attachedSm != null)
            {
                _attachedSm.InputChanged += OnSmInputChanged;
                _attachedSm.TriggerFired += OnSmTriggerFired;
                _attachedSm.TransitionStarted += OnSmTransitionStarted;
                _attachedSm.TransitionCompleted += OnSmTransitionCompleted;
                _attachedSm.AnimationLifecycle += OnSmAnimationLifecycle;
                _attachedSm.EventReported += OnSmEventReported;
                _attachedSm.ListenerDispatched += OnSmListenerDispatched;
            }
        }

        public void Detach()
        {
            if (_attachedRuntime != null)
            {
                _attachedRuntime.RuntimeDiagnostic -= OnRuntimeDiagnostic;
                _attachedRuntime.AnimationLifecycle -= OnRuntimeAnimationLifecycle;
                _attachedRuntime = null;
            }
            if (_attachedSm != null)
            {
                _attachedSm.InputChanged -= OnSmInputChanged;
                _attachedSm.TriggerFired -= OnSmTriggerFired;
                _attachedSm.TransitionStarted -= OnSmTransitionStarted;
                _attachedSm.TransitionCompleted -= OnSmTransitionCompleted;
                _attachedSm.AnimationLifecycle -= OnSmAnimationLifecycle;
                _attachedSm.EventReported -= OnSmEventReported;
                _attachedSm.ListenerDispatched -= OnSmListenerDispatched;
                _attachedSm = null;
            }
        }

        public void Clear()
        {
            _entries.Clear();
            _commands.Clear();
            _logicalTick = 0;
            if (HistoryCleared != null) HistoryCleared(this, EventArgs.Empty);
        }

        public void AdvanceTick(double dtSeconds)
        {
            _logicalTick++;
            if (!_isRecording) return;

            if (!_isReplaying)
            {
                AddCommand(new RecordedCommand
                {
                    LogicalTick = _logicalTick,
                    DtSeconds = dtSeconds,
                    Kind = RecordedCommandKind.Step
                });
            }

            if (_recordTickSteps)
            {
                AppendEntry(ExecutionEventKind.StepExecuted, "Clock", "Tick #" + _logicalTick,
                    string.Format(CultureInfo.InvariantCulture, "dt={0:F4}s", dtSeconds));
            }
        }

        public void RecordCommand(RecordedCommand cmd)
        {
            if (!_isRecording || _isReplaying || cmd == null) return;
            cmd.LogicalTick = _logicalTick;
            AddCommand(cmd);
        }

        public void RecordCustomEntry(ExecutionEventKind kind, string source, string name, string details, string errorContext = null)
        {
            if (!_isRecording) return;
            AppendEntry(kind, source, name, details, errorContext);
        }

        private void AddCommand(RecordedCommand cmd)
        {
            if (cmd == null) return;
            // Coalesce consecutive idle Step commands with identical dt only? No, keep exact dt steps
            // up to capacity so deterministic replay preserves timing accurately.
            if (_commands.Count >= _maxEntries * 4)
            {
                _commands.RemoveAt(0);
            }
            cmd.CommandIndex = _commands.Count;
            _commands.Add(cmd);
        }

        private void AppendEntry(ExecutionEventKind kind, string source, string name, string details, string errorContext = null)
        {
            if (_isReplaying) return;
            if (_entries.Count >= _maxEntries)
            {
                _entries.RemoveAt(0);
                for (int i = 0; i < _entries.Count; i++)
                {
                    _entries[i].SequenceIndex = i;
                }
            }

            var entry = new ExecutionRecordEntry
            {
                SequenceIndex = _entries.Count,
                CommandIndex = _commands.Count - 1,
                TimestampSeconds = _attachedRuntime != null ? _attachedRuntime.CurrentTime : 0.0,
                LogicalTick = _logicalTick,
                Kind = kind,
                Source = source ?? string.Empty,
                Name = name ?? string.Empty,
                Details = details ?? string.Empty,
                ErrorContext = errorContext ?? string.Empty
            };

            if (_attachedRuntime != null)
            {
                var snap = _attachedRuntime.GetRuntimeSnapshot();
                entry.ActiveState = snap.ActiveState;
                entry.ActiveTransition = snap.ActiveTransition;
                var inputs = _attachedRuntime.GetInputs();
                foreach (var kvp in inputs)
                {
                    entry.InputSnapshot[kvp.Key] = kvp.Value;
                }
            }

            _entries.Add(entry);
            if (EntryRecorded != null) EntryRecorded(this, entry);
        }

        private void OnSmInputChanged(object sender, StateMachineInputChangedEventArgs e)
        {
            if (e == null || !_isRecording) return;
            AppendEntry(
                ExecutionEventKind.InputChanged,
                e.IsViewModel ? "ViewModel" : "Input",
                e.InputName,
                string.Format(CultureInfo.InvariantCulture, "{0} -> {1} ({2})", e.OldValue, e.NewValue, e.KindName));
        }

        private void OnSmTriggerFired(object sender, string triggerName)
        {
            if (!_isRecording) return;
            AppendEntry(ExecutionEventKind.EventTriggered, "Trigger", triggerName, "Trigger fired");
        }

        private void OnSmTransitionStarted(object sender, StateMachineTransitionEventArgs e)
        {
            if (e == null || !_isRecording) return;
            AppendEntry(
                ExecutionEventKind.TransitionStarted,
                e.LayerName,
                string.Format("{0} -> {1}", e.FromStateName, e.ToStateName),
                string.Format(CultureInfo.InvariantCulture, "Duration {0:0.###}s", e.Duration));
        }

        private void OnSmTransitionCompleted(object sender, StateMachineTransitionEventArgs e)
        {
            if (e == null || !_isRecording) return;
            AppendEntry(
                ExecutionEventKind.TransitionCompleted,
                e.LayerName,
                string.Format("{0} -> {1}", e.FromStateName, e.ToStateName),
                "Transition completed");
            AppendEntry(
                ExecutionEventKind.StateEntered,
                e.LayerName,
                e.ToStateName,
                string.Format("Entered state '{0}'", e.ToStateName));
        }

        private void OnSmAnimationLifecycle(object sender, StateMachineAnimationEventArgs e)
        {
            RecordAnimationLifecycle(e);
        }

        private void OnRuntimeAnimationLifecycle(object sender, StateMachineAnimationEventArgs e)
        {
            // Avoid double logging if StateMachine already fired it
            if (_attachedSm == null) RecordAnimationLifecycle(e);
        }

        private void RecordAnimationLifecycle(StateMachineAnimationEventArgs e)
        {
            if (e == null || !_isRecording) return;
            ExecutionEventKind kind = ExecutionEventKind.AnimationStarted;
            if (e.Lifecycle == AnimationLifecycleKind.Completed) kind = ExecutionEventKind.AnimationCompleted;
            else if (e.Lifecycle == AnimationLifecycleKind.Looped) kind = ExecutionEventKind.AnimationLooped;

            AppendEntry(
                kind,
                string.IsNullOrEmpty(e.StateName) ? "Clip" : e.StateName,
                string.IsNullOrEmpty(e.ClipName) ? e.StateName : e.ClipName,
                e.Lifecycle.ToString());
        }

        private void OnSmEventReported(object sender, string eventName)
        {
            if (!_isRecording) return;
            AppendEntry(ExecutionEventKind.ReportedEvent, "Listener", eventName, "Reported event");
        }

        private void OnSmListenerDispatched(object sender, StateMachineListenerEventArgs e)
        {
            if (e == null || !_isRecording) return;
            // Skip high-frequency PointerMove noise unless an input or state change actually results
            if (e.EventKind == PointerEventKind.Move || e.EventKind == PointerEventKind.PointerMove) return;

            ExecutionEventKind kind = (e.EventKind == PointerEventKind.Keyboard || e.EventKind == PointerEventKind.TextInput)
                ? ExecutionEventKind.KeyboardEvent
                : ExecutionEventKind.PointerEvent;

            string details = string.IsNullOrEmpty(e.KeyOrText)
                ? string.Format("TargetNode={0}", e.TargetNodeId)
                : string.Format("TargetNode={0}, Data='{1}'", e.TargetNodeId, e.KeyOrText);

            AppendEntry(kind, e.ListenerName, e.EventKind.ToString(), details);
        }

        private void OnRuntimeDiagnostic(object sender, StateMachineDiagnosticEventArgs e)
        {
            if (e == null || !_isRecording) return;
            AppendEntry(
                e.IsError ? ExecutionEventKind.RuntimeError : ExecutionEventKind.RuntimeWarning,
                "Runtime",
                e.Code,
                e.Message,
                e.Context);
        }
    }
}
