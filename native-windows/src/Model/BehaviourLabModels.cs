using System;
using System.Collections.Generic;
using System.Globalization;

namespace Kerf.Model
{
    public enum ScenarioActionType
    {
        TriggerEvent = 0,
        SetInput = 1,
        ToggleBoolInput = 2,
        ChangeNumberInput = 3,
        ChangeStringInput = 4,
        WaitDuration = 5,
        WaitUntilState = 6,
        RestartAnimation = 7,
        ResetSimulation = 8,
        PauseExecution = 9,
        ResumeExecution = 10,
        PointerEvent = 11,
        KeyInput = 12,
        SemanticAction = 13
    }

    public enum ScenarioAssertionType
    {
        ExpectedState = 0,
        ExpectedInputValue = 1,
        ExpectedEvent = 2,
        ExpectedTransition = 3,
        AnimationCompleted = 4,
        NoRuntimeError = 5
    }

    public enum AssertionComparisonOp
    {
        Equals = 0,
        NotEquals = 1,
        GreaterThan = 2,
        LessThan = 3,
        Contains = 4
    }

    public enum ExecutionEventKind
    {
        SimulationStarted = 0,
        SimulationPaused = 1,
        SimulationResumed = 2,
        SimulationReset = 3,
        StepExecuted = 4,
        PointerEvent = 5,
        KeyboardEvent = 6,
        EventTriggered = 7,
        InputChanged = 8,
        TransitionStarted = 9,
        TransitionCompleted = 10,
        StateEntered = 11,
        AnimationStarted = 12,
        AnimationCompleted = 13,
        AnimationLooped = 14,
        ReportedEvent = 15,
        RuntimeWarning = 16,
        RuntimeError = 17
    }

    public enum RuntimeExecutionSource
    {
        EditorPreview = 0,
        ExportedKerfFile = 1,
        ExportedKfxPackage = 2,
        StandaloneRuntime = 3
    }

    public class TestConfiguration
    {
        public string Name { get; set; }
        public double ViewportWidth { get; set; }
        public double ViewportHeight { get; set; }
        public double PlaybackSpeed { get; set; }
        public bool ReducedMotion { get; set; }
        public string StartingStateName { get; set; }
        public double StepDtSeconds { get; set; }
        public double TimeoutSeconds { get; set; }
        public Dictionary<string, object> InitialInputs { get; set; }

        public TestConfiguration()
        {
            Name = "Default";
            ViewportWidth = 800.0;
            ViewportHeight = 600.0;
            PlaybackSpeed = 1.0;
            ReducedMotion = false;
            StartingStateName = string.Empty;
            StepDtSeconds = 1.0 / 60.0;
            TimeoutSeconds = 5.0;
            InitialInputs = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        }

        public TestConfiguration Clone()
        {
            var copy = new TestConfiguration
            {
                Name = Name,
                ViewportWidth = ViewportWidth,
                ViewportHeight = ViewportHeight,
                PlaybackSpeed = PlaybackSpeed,
                ReducedMotion = ReducedMotion,
                StartingStateName = StartingStateName,
                StepDtSeconds = StepDtSeconds,
                TimeoutSeconds = TimeoutSeconds,
                InitialInputs = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
            };
            if (InitialInputs != null)
            {
                foreach (var kvp in InitialInputs)
                {
                    copy.InitialInputs[kvp.Key] = kvp.Value;
                }
            }
            return copy;
        }
    }

    public class ScenarioAction
    {
        public string Id { get; set; }
        public ScenarioActionType Type { get; set; }
        public string Description { get; set; }
        public Dictionary<string, object> Parameters { get; set; }

        public ScenarioAction()
        {
            Id = "act_" + Guid.NewGuid().ToString("N").Substring(0, 12);
            Type = ScenarioActionType.TriggerEvent;
            Description = string.Empty;
            Parameters = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        }

        public ScenarioAction(ScenarioActionType type) : this()
        {
            Type = type;
        }

        public string GetStringParam(string key, string fallback = "")
        {
            if (Parameters == null || string.IsNullOrEmpty(key)) return fallback;
            object val;
            if (Parameters.TryGetValue(key, out val) && val != null)
            {
                return Convert.ToString(val, CultureInfo.InvariantCulture);
            }
            foreach (var kvp in Parameters)
            {
                if (string.Equals(kvp.Key, key, StringComparison.OrdinalIgnoreCase) && kvp.Value != null)
                {
                    return Convert.ToString(kvp.Value, CultureInfo.InvariantCulture);
                }
            }
            return fallback;
        }

        public double GetDoubleParam(string key, double fallback = 0.0)
        {
            if (Parameters == null || string.IsNullOrEmpty(key)) return fallback;
            object val = null;
            if (!Parameters.TryGetValue(key, out val))
            {
                foreach (var kvp in Parameters)
                {
                    if (string.Equals(kvp.Key, key, StringComparison.OrdinalIgnoreCase))
                    {
                        val = kvp.Value;
                        break;
                    }
                }
            }
            if (val == null) return fallback;
            if (val is bool) return ((bool)val) ? 1.0 : 0.0;
            double parsed;
            if (double.TryParse(Convert.ToString(val, CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out parsed))
            {
                return parsed;
            }
            return fallback;
        }

        public bool GetBoolParam(string key, bool fallback = false)
        {
            if (Parameters == null || string.IsNullOrEmpty(key)) return fallback;
            object val = null;
            if (!Parameters.TryGetValue(key, out val))
            {
                foreach (var kvp in Parameters)
                {
                    if (string.Equals(kvp.Key, key, StringComparison.OrdinalIgnoreCase))
                    {
                        val = kvp.Value;
                        break;
                    }
                }
            }
            if (val == null) return fallback;
            if (val is bool) return (bool)val;
            string str = Convert.ToString(val, CultureInfo.InvariantCulture);
            bool b;
            if (bool.TryParse(str, out b)) return b;
            double num;
            if (double.TryParse(str, NumberStyles.Any, CultureInfo.InvariantCulture, out num)) return num > 0.5;
            return fallback;
        }

        public void SetParam(string key, object value)
        {
            if (Parameters == null) Parameters = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            Parameters[key] = value;
        }

        public ScenarioAction Clone(bool preserveId = false)
        {
            var copy = new ScenarioAction
            {
                Id = preserveId && !string.IsNullOrEmpty(Id) ? Id : ("act_" + Guid.NewGuid().ToString("N").Substring(0, 12)),
                Type = Type,
                Description = Description,
                Parameters = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
            };
            if (Parameters != null)
            {
                foreach (var kvp in Parameters)
                {
                    copy.Parameters[kvp.Key] = kvp.Value;
                }
            }
            return copy;
        }

        public string ToDisplaySummary()
        {
            switch (Type)
            {
                case ScenarioActionType.TriggerEvent:
                    return string.Format("Trigger '{0}'", GetStringParam("name", GetStringParam("event", "")));
                case ScenarioActionType.SetInput:
                    return string.Format("Set '{0}' = {1}", GetStringParam("name", ""), GetStringParam("value", ""));
                case ScenarioActionType.ToggleBoolInput:
                    return string.Format("Toggle '{0}'", GetStringParam("name", ""));
                case ScenarioActionType.ChangeNumberInput:
                    return string.Format("Set number '{0}' = {1}", GetStringParam("name", ""), GetDoubleParam("value", 0.0).ToString("0.###", CultureInfo.InvariantCulture));
                case ScenarioActionType.ChangeStringInput:
                    return string.Format("Set string '{0}' = \"{1}\"", GetStringParam("name", ""), GetStringParam("value", ""));
                case ScenarioActionType.WaitDuration:
                    return string.Format("Wait {0:0} ms", GetDoubleParam("durationMs", 250.0));
                case ScenarioActionType.WaitUntilState:
                    return string.Format("Wait until state '{0}' (timeout {1:0} ms)", GetStringParam("stateName", ""), GetDoubleParam("timeoutMs", 3000.0));
                case ScenarioActionType.RestartAnimation:
                    return "Restart animation";
                case ScenarioActionType.ResetSimulation:
                    return "Reset simulation";
                case ScenarioActionType.PauseExecution:
                    return "Pause execution";
                case ScenarioActionType.ResumeExecution:
                    return "Resume execution";
                case ScenarioActionType.PointerEvent:
                    return string.Format("Pointer {0} on '{1}'", GetStringParam("eventKind", "Click"), GetStringParam("targetLayer", "Canvas"));
                case ScenarioActionType.KeyInput:
                    return string.Format("Key '{0}'", GetStringParam("key", ""));
                case ScenarioActionType.SemanticAction:
                    return string.Format("Semantic '{0}'", GetStringParam("action", ""));
                default:
                    return Type.ToString();
            }
        }
    }

    public class ScenarioAssertion
    {
        public string Id { get; set; }
        public ScenarioAssertionType Type { get; set; }
        public string Target { get; set; }
        public AssertionComparisonOp Operator { get; set; }
        public object Expected { get; set; }
        public string Description { get; set; }

        public ScenarioAssertion()
        {
            Id = "asr_" + Guid.NewGuid().ToString("N").Substring(0, 12);
            Type = ScenarioAssertionType.ExpectedState;
            Target = string.Empty;
            Operator = AssertionComparisonOp.Equals;
            Expected = string.Empty;
            Description = string.Empty;
        }

        public ScenarioAssertion(ScenarioAssertionType type, string target, object expected, string description = null) : this()
        {
            Type = type;
            Target = target ?? string.Empty;
            Expected = expected;
            Description = description ?? string.Empty;
        }

        public ScenarioAssertion Clone(bool preserveId = false)
        {
            return new ScenarioAssertion
            {
                Id = preserveId && !string.IsNullOrEmpty(Id) ? Id : ("asr_" + Guid.NewGuid().ToString("N").Substring(0, 12)),
                Type = Type,
                Target = Target,
                Operator = Operator,
                Expected = Expected,
                Description = Description
            };
        }

        public string ToDisplaySummary()
        {
            if (!string.IsNullOrEmpty(Description)) return Description;
            switch (Type)
            {
                case ScenarioAssertionType.ExpectedState:
                    return string.Format("Expect state == '{0}'", Expected ?? "");
                case ScenarioAssertionType.ExpectedInputValue:
                    return string.Format("Expect input '{0}' {1} '{2}'", Target, Operator, Expected ?? "");
                case ScenarioAssertionType.ExpectedEvent:
                    return string.Format("Expect event '{0}'", Expected ?? Target);
                case ScenarioAssertionType.ExpectedTransition:
                    return string.Format("Expect transition '{0}' -> '{1}'", Target, Expected ?? "");
                case ScenarioAssertionType.AnimationCompleted:
                    return string.IsNullOrEmpty(Target)
                        ? "Expect animation completed"
                        : string.Format("Expect animation '{0}' completed", Target);
                case ScenarioAssertionType.NoRuntimeError:
                    return "Expect no runtime errors";
                default:
                    return Type.ToString();
            }
        }
    }

    public class BehaviourScenario
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }
        public string Category { get; set; }
        public int OrderIndex { get; set; }
        public bool IsSelected { get; set; }
        public List<ScenarioAction> Actions { get; set; }
        public List<ScenarioAssertion> Assertions { get; set; }
        public TestConfiguration Configuration { get; set; }

        public BehaviourScenario()
        {
            Id = "scn_" + Guid.NewGuid().ToString("N").Substring(0, 12);
            Name = "New Scenario";
            Description = string.Empty;
            Category = "General";
            OrderIndex = 0;
            IsSelected = true;
            Actions = new List<ScenarioAction>();
            Assertions = new List<ScenarioAssertion>();
            Configuration = new TestConfiguration();
        }

        public BehaviourScenario Clone(bool preserveId = false)
        {
            var copy = new BehaviourScenario
            {
                Id = preserveId && !string.IsNullOrEmpty(Id) ? Id : ("scn_" + Guid.NewGuid().ToString("N").Substring(0, 12)),
                Name = preserveId ? Name : (Name + " Copy"),
                Description = Description,
                Category = Category,
                OrderIndex = OrderIndex,
                IsSelected = IsSelected,
                Actions = new List<ScenarioAction>(),
                Assertions = new List<ScenarioAssertion>(),
                Configuration = Configuration != null ? Configuration.Clone() : new TestConfiguration()
            };
            if (Actions != null)
            {
                for (int i = 0; i < Actions.Count; i++)
                {
                    if (Actions[i] != null) copy.Actions.Add(Actions[i].Clone(preserveId));
                }
            }
            if (Assertions != null)
            {
                for (int i = 0; i < Assertions.Count; i++)
                {
                    if (Assertions[i] != null) copy.Assertions.Add(Assertions[i].Clone(preserveId));
                }
            }
            return copy;
        }
    }

    public class ExecutionRecordEntry
    {
        public int SequenceIndex { get; set; }
        public int CommandIndex { get; set; }
        public double TimestampSeconds { get; set; }
        public int LogicalTick { get; set; }
        public ExecutionEventKind Kind { get; set; }
        public string Source { get; set; }
        public string Name { get; set; }
        public string Details { get; set; }
        public string ActiveState { get; set; }
        public string ActiveTransition { get; set; }
        public Dictionary<string, object> InputSnapshot { get; set; }
        public string ErrorContext { get; set; }

        public ExecutionRecordEntry()
        {
            CommandIndex = -1;
            Source = string.Empty;
            Name = string.Empty;
            Details = string.Empty;
            ActiveState = string.Empty;
            ActiveTransition = string.Empty;
            InputSnapshot = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            ErrorContext = string.Empty;
        }
    }

    public class AssertionResult
    {
        public string AssertionId { get; set; }
        public ScenarioAssertionType Type { get; set; }
        public string Description { get; set; }
        public bool Passed { get; set; }
        public string ExpectedDisplay { get; set; }
        public string ActualDisplay { get; set; }
        public string ErrorMessage { get; set; }
    }

    public class ScenarioRunReport
    {
        public string ScenarioId { get; set; }
        public string ScenarioName { get; set; }
        public string ConfigurationName { get; set; }
        public RuntimeExecutionSource RuntimeSource { get; set; }
        public bool Passed { get; set; }
        public int ExecutedSteps { get; set; }
        public int TotalSteps { get; set; }
        public int PassedAssertions { get; set; }
        public int FailedAssertions { get; set; }
        public double DurationMs { get; set; }
        public string FinalState { get; set; }
        public string ErrorSummary { get; set; }
        public List<AssertionResult> AssertionResults { get; set; }
        public List<ExecutionRecordEntry> TimelineEvents { get; set; }

        public ScenarioRunReport()
        {
            ScenarioId = string.Empty;
            ScenarioName = string.Empty;
            ConfigurationName = "Default";
            FinalState = string.Empty;
            ErrorSummary = string.Empty;
            AssertionResults = new List<AssertionResult>();
            TimelineEvents = new List<ExecutionRecordEntry>();
        }
    }

    public class CompatibilityMatrixReport
    {
        public string ScenarioId { get; set; }
        public string ScenarioName { get; set; }
        public List<ScenarioRunReport> VariantReports { get; set; }

        public CompatibilityMatrixReport()
        {
            ScenarioId = string.Empty;
            ScenarioName = string.Empty;
            VariantReports = new List<ScenarioRunReport>();
        }

        public bool AllPassed
        {
            get
            {
                if (VariantReports == null || VariantReports.Count == 0) return false;
                for (int i = 0; i < VariantReports.Count; i++)
                {
                    if (VariantReports[i] != null && !VariantReports[i].Passed) return false;
                }
                return true;
            }
        }
    }

    public class BehaviourLabData
    {
        public string SchemaVersion { get; set; }
        public List<BehaviourScenario> Scenarios { get; set; }
        public List<TestConfiguration> SharedConfigurations { get; set; }
        public List<ScenarioRunReport> LastRunReports { get; set; }

        public BehaviourLabData()
        {
            SchemaVersion = "1.0.0";
            Scenarios = new List<BehaviourScenario>();
            SharedConfigurations = new List<TestConfiguration>();
            LastRunReports = new List<ScenarioRunReport>();
        }
    }
}
