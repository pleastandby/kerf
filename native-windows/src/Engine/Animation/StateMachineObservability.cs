using System;

namespace Kerf.Engine.Animation
{
    public enum AnimationLifecycleKind
    {
        Started = 0,
        Completed = 1,
        Looped = 2
    }

    public class StateMachineInputChangedEventArgs : EventArgs
    {
        public string InputName { get; private set; }
        public string KindName { get; private set; }
        public object OldValue { get; private set; }
        public object NewValue { get; private set; }
        public bool IsViewModel { get; private set; }

        public StateMachineInputChangedEventArgs(string inputName, string kindName, object oldValue, object newValue, bool isViewModel)
        {
            InputName = inputName ?? string.Empty;
            KindName = kindName ?? string.Empty;
            OldValue = oldValue;
            NewValue = newValue;
            IsViewModel = isViewModel;
        }
    }

    public class StateMachineTransitionEventArgs : EventArgs
    {
        public int LayerIndex { get; private set; }
        public string LayerName { get; private set; }
        public int FromStateIndex { get; private set; }
        public string FromStateName { get; private set; }
        public int ToStateIndex { get; private set; }
        public string ToStateName { get; private set; }
        public string TransitionId { get; private set; }
        public double Duration { get; private set; }
        public bool IsCompleted { get; private set; }

        public StateMachineTransitionEventArgs(
            int layerIndex,
            string layerName,
            int fromStateIndex,
            string fromStateName,
            int toStateIndex,
            string toStateName,
            string transitionId,
            double duration,
            bool isCompleted)
        {
            LayerIndex = layerIndex;
            LayerName = layerName ?? string.Empty;
            FromStateIndex = fromStateIndex;
            FromStateName = fromStateName ?? string.Empty;
            ToStateIndex = toStateIndex;
            ToStateName = toStateName ?? string.Empty;
            TransitionId = transitionId ?? string.Empty;
            Duration = duration;
            IsCompleted = isCompleted;
        }
    }

    public class StateMachineAnimationEventArgs : EventArgs
    {
        public int LayerIndex { get; private set; }
        public string StateName { get; private set; }
        public string ClipName { get; private set; }
        public AnimationLifecycleKind Lifecycle { get; private set; }

        public StateMachineAnimationEventArgs(int layerIndex, string stateName, string clipName, AnimationLifecycleKind lifecycle)
        {
            LayerIndex = layerIndex;
            StateName = stateName ?? string.Empty;
            ClipName = clipName ?? string.Empty;
            Lifecycle = lifecycle;
        }
    }

    public class StateMachineListenerEventArgs : EventArgs
    {
        public uint TargetNodeId { get; private set; }
        public PointerEventKind EventKind { get; private set; }
        public string ListenerName { get; private set; }
        public string KeyOrText { get; private set; }

        public StateMachineListenerEventArgs(uint targetNodeId, PointerEventKind eventKind, string listenerName, string keyOrText)
        {
            TargetNodeId = targetNodeId;
            EventKind = eventKind;
            ListenerName = listenerName ?? string.Empty;
            KeyOrText = keyOrText ?? string.Empty;
        }
    }

    public class StateMachineDiagnosticEventArgs : EventArgs
    {
        public string Code { get; private set; }
        public string Message { get; private set; }
        public string Context { get; private set; }
        public bool IsError { get; private set; }

        public StateMachineDiagnosticEventArgs(string code, string message, string context = null, bool isError = true)
        {
            Code = code ?? "RUNTIME_DIAGNOSTIC";
            Message = message ?? string.Empty;
            Context = context ?? string.Empty;
            IsError = isError;
        }
    }
}
