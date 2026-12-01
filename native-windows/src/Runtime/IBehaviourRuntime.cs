using System;
using System.Collections.Generic;
using System.Windows;
using Kerf.Engine.Animation;
using Kerf.Model;

namespace Kerf.Runtime
{
    public class BehaviourInputSnapshot
    {
        public string Name { get; set; }
        public string Kind { get; set; }
        public object Value { get; set; }
        public bool IsViewModel { get; set; }
    }

    public class BehaviourLayerStateSnapshot
    {
        public int LayerIndex { get; set; }
        public string LayerName { get; set; }
        public string ActiveState { get; set; }
        public string ActiveTransition { get; set; }
        public double TransitionProgress { get; set; }
        public bool IsFinished { get; set; }
        public double TimeInState { get; set; }
    }

    public class BehaviourRuntimeSnapshot
    {
        public string StateMachineName { get; set; }
        public string ActiveState { get; set; }
        public string ActiveTransition { get; set; }
        public double TransitionProgress { get; set; }
        public string PlaybackStatus { get; set; }
        public double CurrentTime { get; set; }
        public double PlaybackSpeed { get; set; }
        public bool ReducedMotion { get; set; }
        public double ViewportWidth { get; set; }
        public double ViewportHeight { get; set; }
        public bool IsFinished { get; set; }
        public List<BehaviourLayerStateSnapshot> Layers { get; set; }
        public List<BehaviourInputSnapshot> Inputs { get; set; }
        public List<string> ReportedEvents { get; set; }
        public List<string> RuntimeErrors { get; set; }

        public BehaviourRuntimeSnapshot()
        {
            StateMachineName = string.Empty;
            ActiveState = string.Empty;
            ActiveTransition = string.Empty;
            PlaybackStatus = "Stopped";
            Layers = new List<BehaviourLayerStateSnapshot>();
            Inputs = new List<BehaviourInputSnapshot>();
            ReportedEvents = new List<string>();
            RuntimeErrors = new List<string>();
        }
    }

    public interface IBehaviourRuntime
    {
        KerfDocument Document { get; }
        StateMachineRuntime StateMachine { get; }
        bool IsPlaying { get; }
        double CurrentTime { get; }
        double PlaybackSpeed { get; set; }
        bool ReducedMotion { get; set; }
        double ViewportWidth { get; }
        double ViewportHeight { get; }

        void LoadDocument(KerfDocument doc);
        void LoadFile(string filePath);

        void Start();
        void Pause();
        void Resume();
        void Reset();
        void RestartAnimation();
        void Step(double dt);

        bool TriggerEvent(string name);
        bool SetInput(string name, object value);

        bool DispatchPointerEvent(string layerTarget, PointerEventKind kind, System.Windows.Point? canvasPt = null);
        void DispatchKeyDown(string keyName);
        void DispatchTextInput(string text);
        void DispatchSemanticAction(string actionName, string targetLayer = null);

        void SetViewportSize(double width, double height);

        string GetCurrentState();
        IDictionary<string, object> GetInputs();
        IList<string> GetEventHistory();
        IList<string> GetRuntimeErrors();
        BehaviourRuntimeSnapshot GetRuntimeSnapshot();
    }
}
