using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using Kerf.Engine.Animation;
using Kerf.Model;
using Kerf.Runtime;
using Point = System.Windows.Point;

namespace Kerf.Engine.BehaviourLab
{
    public static class BehaviourScenarioRunner
    {
        public static ScenarioRunReport RunScenario(
            KerfDocument document,
            BehaviourScenario scenario,
            TestConfiguration overrideConfig = null,
            RuntimeExecutionSource source = RuntimeExecutionSource.EditorPreview)
        {
            if (document == null) throw new ArgumentNullException("document");
            if (scenario == null) throw new ArgumentNullException("scenario");

            var session = new BehaviourSession();
            TestConfiguration config = overrideConfig != null
                ? overrideConfig.Clone()
                : (scenario.Configuration != null ? scenario.Configuration.Clone() : new TestConfiguration());
            session.LoadDocument(document, config, source);
            return ExecuteScenarioOnSession(session, scenario, config, source);
        }

        public static ScenarioRunReport RunScenarioFromFile(
            string exportedFilePath,
            BehaviourScenario scenario,
            TestConfiguration overrideConfig = null)
        {
            if (string.IsNullOrEmpty(exportedFilePath)) throw new ArgumentNullException("exportedFilePath");
            if (scenario == null) throw new ArgumentNullException("scenario");

            var session = new BehaviourSession();
            TestConfiguration config = overrideConfig != null
                ? overrideConfig.Clone()
                : (scenario.Configuration != null ? scenario.Configuration.Clone() : new TestConfiguration());
            session.LoadFile(exportedFilePath, config);
            return ExecuteScenarioOnSession(session, scenario, config, session.SourceKind);
        }

        public static List<ScenarioRunReport> RunScenarios(
            KerfDocument document,
            IEnumerable<BehaviourScenario> scenarios,
            RuntimeExecutionSource source = RuntimeExecutionSource.EditorPreview)
        {
            var reports = new List<ScenarioRunReport>();
            if (document == null || scenarios == null) return reports;
            foreach (var scenario in scenarios)
            {
                if (scenario == null) continue;
                reports.Add(RunScenario(document, scenario, null, source));
            }
            return reports;
        }

        public static ScenarioRunReport ExecuteScenarioOnSession(
            BehaviourSession session,
            BehaviourScenario scenario,
            TestConfiguration config,
            RuntimeExecutionSource source)
        {
            var sw = Stopwatch.StartNew();
            var report = new ScenarioRunReport
            {
                ScenarioId = scenario.Id,
                ScenarioName = scenario.Name,
                ConfigurationName = config != null && !string.IsNullOrEmpty(config.Name) ? config.Name : "Default",
                RuntimeSource = source,
                TotalSteps = scenario.Actions != null ? scenario.Actions.Count : 0
            };

            session.Start();
            string stepFailure = null;

            if (scenario.Actions != null)
            {
                for (int i = 0; i < scenario.Actions.Count; i++)
                {
                    ScenarioAction action = scenario.Actions[i];
                    if (action == null) continue;

                    string err;
                    bool ok = ExecuteAction(session, action, config, scenario.Name, i, out err);
                    report.ExecutedSteps++;
                    if (!ok)
                    {
                        stepFailure = err;
                        session.Recorder.RecordCustomEntry(
                            ExecutionEventKind.RuntimeError,
                            "ScenarioRunner",
                            "ActionFailed",
                            err,
                            string.Format("Scenario '{0}', Step #{1} ({2})", scenario.Name, i + 1, action.ToDisplaySummary()));
                        break;
                    }
                }
            }

            // Always evaluate assertions against actual runtime state and recorded timeline
            int passedAssertions = 0;
            int failedAssertions = 0;
            if (scenario.Assertions != null)
            {
                for (int i = 0; i < scenario.Assertions.Count; i++)
                {
                    ScenarioAssertion assertion = scenario.Assertions[i];
                    if (assertion == null) continue;
                    AssertionResult res = EvaluateAssertion(session, scenario.Name, assertion);
                    report.AssertionResults.Add(res);
                    if (res.Passed) passedAssertions++;
                    else failedAssertions++;
                }
            }

            // If no explicit assertions were added, check for runtime errors at least
            if ((scenario.Assertions == null || scenario.Assertions.Count == 0) && string.IsNullOrEmpty(stepFailure))
            {
                var noErrCheck = EvaluateAssertion(session, scenario.Name, new ScenarioAssertion(
                    ScenarioAssertionType.NoRuntimeError,
                    string.Empty,
                    true,
                    "Implicit runtime error check"));
                report.AssertionResults.Add(noErrCheck);
                if (noErrCheck.Passed) passedAssertions++;
                else failedAssertions++;
            }

            sw.Stop();
            report.PassedAssertions = passedAssertions;
            report.FailedAssertions = failedAssertions;
            report.DurationMs = sw.Elapsed.TotalMilliseconds;
            report.FinalState = session.Runtime.GetCurrentState();
            report.TimelineEvents = new List<ExecutionRecordEntry>(session.Recorder.Entries);
            report.Passed = string.IsNullOrEmpty(stepFailure) && failedAssertions == 0;

            if (!report.Passed)
            {
                var errors = new List<string>();
                if (!string.IsNullOrEmpty(stepFailure)) errors.Add(stepFailure);
                for (int i = 0; i < report.AssertionResults.Count; i++)
                {
                    var ar = report.AssertionResults[i];
                    if (ar != null && !ar.Passed && !string.IsNullOrEmpty(ar.ErrorMessage))
                    {
                        errors.Add(ar.ErrorMessage);
                    }
                }
                report.ErrorSummary = string.Join(" | ", errors.ToArray());
            }

            return report;
        }

        public static bool ExecuteAction(
            BehaviourSession session,
            ScenarioAction action,
            TestConfiguration config,
            string scenarioName,
            int actionIndex,
            out string error)
        {
            error = null;
            if (session == null || action == null)
            {
                error = "Invalid session or action.";
                return false;
            }

            double dt = (config != null && config.StepDtSeconds > 0.0001) ? config.StepDtSeconds : (1.0 / 60.0);
            string ctxPrefix = string.Format("Scenario '{0}', Step #{1} ({2}): ", scenarioName, actionIndex + 1, action.Type);

            switch (action.Type)
            {
                case ScenarioActionType.TriggerEvent:
                    {
                        string eventName = action.GetStringParam("name", action.GetStringParam("event", string.Empty));
                        if (!session.TriggerEvent(eventName))
                        {
                            error = ctxPrefix + string.Format("Trigger/event '{0}' failed (missing or invalid trigger input).", eventName);
                            return false;
                        }
                        session.Step(dt);
                        return true;
                    }

                case ScenarioActionType.SetInput:
                    {
                        string inputName = action.GetStringParam("name", string.Empty);
                        object rawVal = action.Parameters != null && action.Parameters.ContainsKey("value")
                            ? action.Parameters["value"]
                            : action.GetStringParam("value", string.Empty);
                        if (!session.SetInput(inputName, rawVal))
                        {
                            error = ctxPrefix + string.Format("Failed to set input '{0}' to '{1}'.", inputName, rawVal);
                            return false;
                        }
                        session.Step(dt);
                        return true;
                    }

                case ScenarioActionType.ToggleBoolInput:
                    {
                        string inputName = action.GetStringParam("name", string.Empty);
                        var inputs = session.Runtime.GetInputs();
                        object currentObj;
                        if (!inputs.TryGetValue(inputName, out currentObj))
                        {
                            error = ctxPrefix + string.Format("Unknown Bool input '{0}'.", inputName);
                            return false;
                        }
                        bool curBool = (currentObj is bool) ? (bool)currentObj : Convert.ToDouble(currentObj, CultureInfo.InvariantCulture) > 0.5;
                        if (!session.SetInput(inputName, !curBool))
                        {
                            error = ctxPrefix + string.Format("Failed to toggle Bool input '{0}'.", inputName);
                            return false;
                        }
                        session.Step(dt);
                        return true;
                    }

                case ScenarioActionType.ChangeNumberInput:
                    {
                        string inputName = action.GetStringParam("name", string.Empty);
                        double numVal = action.GetDoubleParam("value", 0.0);
                        if (!session.SetInput(inputName, numVal))
                        {
                            error = ctxPrefix + string.Format("Failed to set Number input '{0}' = {1}.", inputName, numVal);
                            return false;
                        }
                        session.Step(dt);
                        return true;
                    }

                case ScenarioActionType.ChangeStringInput:
                    {
                        string inputName = action.GetStringParam("name", string.Empty);
                        string strVal = action.GetStringParam("value", string.Empty);
                        if (!session.SetInput(inputName, strVal))
                        {
                            error = ctxPrefix + string.Format("Failed to set String/Text input '{0}' = '{1}'.", inputName, strVal);
                            return false;
                        }
                        session.Step(dt);
                        return true;
                    }

                case ScenarioActionType.WaitDuration:
                    {
                        double durationMs = action.GetDoubleParam("durationMs", -1.0);
                        if (durationMs < 0.0)
                        {
                            durationMs = action.GetDoubleParam("seconds", 0.25) * 1000.0;
                        }
                        double totalSeconds = Math.Max(0.0, durationMs / 1000.0);
                        int steps = Math.Max(1, (int)Math.Ceiling(totalSeconds / dt));
                        double stepDt = totalSeconds > 0.0 ? (totalSeconds / steps) : 0.0;
                        for (int s = 0; s < steps; s++)
                        {
                            session.Step(stepDt);
                        }
                        return true;
                    }

                case ScenarioActionType.WaitUntilState:
                    {
                        string expectedState = action.GetStringParam("stateName", action.GetStringParam("state", string.Empty));
                        double defaultTimeoutMs = (config != null && config.TimeoutSeconds > 0.0) ? config.TimeoutSeconds * 1000.0 : 5000.0;
                        double timeoutMs = action.GetDoubleParam("timeoutMs", defaultTimeoutMs);
                        int maxSteps = Math.Max(1, (int)Math.Ceiling(Math.Max(0.016, timeoutMs / 1000.0) / dt));

                        for (int s = 0; s <= maxSteps; s++)
                        {
                            string cur = session.Runtime.GetCurrentState();
                            if (string.Equals(cur, expectedState, StringComparison.OrdinalIgnoreCase))
                            {
                                return true;
                            }
                            if (s < maxSteps) session.Step(dt);
                        }

                        error = ctxPrefix + string.Format(
                            "Scenario timeout after {0:0}ms: expected state '{1}' was not reached (actual state: '{2}').",
                            timeoutMs, expectedState, session.Runtime.GetCurrentState());
                        return false;
                    }

                case ScenarioActionType.RestartAnimation:
                    session.RestartAnimation();
                    return true;

                case ScenarioActionType.ResetSimulation:
                    session.Reset();
                    session.Start();
                    return true;

                case ScenarioActionType.PauseExecution:
                    session.Pause();
                    return true;

                case ScenarioActionType.ResumeExecution:
                    session.Resume();
                    return true;

                case ScenarioActionType.PointerEvent:
                    {
                        string targetLayer = action.GetStringParam("targetLayer", "Canvas");
                        string kindName = action.GetStringParam("eventKind", "Click");
                        PointerEventKind kind;
                        if (!Enum.TryParse<PointerEventKind>(kindName, true, out kind))
                        {
                            error = ctxPrefix + string.Format("Unknown pointer event kind '{0}'.", kindName);
                            return false;
                        }
                        Point? pt = null;
                        if (action.Parameters != null && (action.Parameters.ContainsKey("x") || action.Parameters.ContainsKey("y")))
                        {
                            pt = new Point(action.GetDoubleParam("x", 0.0), action.GetDoubleParam("y", 0.0));
                        }
                        if (!session.DispatchLayerPointerEvent(targetLayer, kind, pt))
                        {
                            error = ctxPrefix + string.Format("Pointer event '{0}' failed on target '{1}'.", kind, targetLayer);
                            return false;
                        }
                        session.Step(dt);
                        return true;
                    }

                case ScenarioActionType.KeyInput:
                    {
                        string key = action.GetStringParam("key", "Space");
                        session.DispatchKeyDown(key);
                        session.Step(dt);
                        return true;
                    }

                case ScenarioActionType.SemanticAction:
                    {
                        string semAction = action.GetStringParam("action", string.Empty);
                        string targetLayer = action.GetStringParam("targetLayer", string.Empty);
                        session.DispatchSemanticAction(semAction, targetLayer);
                        session.Step(dt);
                        return true;
                    }

                default:
                    error = ctxPrefix + "Unsupported action type.";
                    return false;
            }
        }

        public static AssertionResult EvaluateAssertion(
            BehaviourSession session,
            string scenarioName,
            ScenarioAssertion assertion)
        {
            var result = new AssertionResult
            {
                AssertionId = assertion.Id,
                Type = assertion.Type,
                Description = assertion.ToDisplaySummary(),
                Passed = false
            };

            var snap = session.Runtime.GetRuntimeSnapshot();
            var timeline = session.Recorder.Entries;

            switch (assertion.Type)
            {
                case ScenarioAssertionType.ExpectedState:
                    {
                        string expected = assertion.Expected != null ? Convert.ToString(assertion.Expected, CultureInfo.InvariantCulture) : string.Empty;
                        string actual = snap.ActiveState ?? string.Empty;
                        bool match = string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
                        if (assertion.Operator == AssertionComparisonOp.NotEquals) match = !match;
                        result.Passed = match;
                        result.ExpectedDisplay = expected;
                        result.ActualDisplay = actual;
                        if (!match)
                        {
                            result.ErrorMessage = string.Format(
                                "Scenario '{0}': Expected active state '{1}', but actual state was '{2}'.",
                                scenarioName, expected, actual);
                        }
                        break;
                    }

                case ScenarioAssertionType.ExpectedInputValue:
                    {
                        string inputName = assertion.Target ?? string.Empty;
                        var inputs = session.Runtime.GetInputs();
                        object actualObj;
                        if (!inputs.TryGetValue(inputName, out actualObj))
                        {
                            result.Passed = false;
                            result.ExpectedDisplay = Convert.ToString(assertion.Expected, CultureInfo.InvariantCulture);
                            result.ActualDisplay = "<missing>";
                            result.ErrorMessage = string.Format(
                                "Scenario '{0}': Input '{1}' does not exist in runtime.",
                                scenarioName, inputName);
                            break;
                        }

                        result.ExpectedDisplay = Convert.ToString(assertion.Expected, CultureInfo.InvariantCulture);
                        result.ActualDisplay = Convert.ToString(actualObj, CultureInfo.InvariantCulture);
                        result.Passed = CompareValues(actualObj, assertion.Expected, assertion.Operator);
                        if (!result.Passed)
                        {
                            result.ErrorMessage = string.Format(
                                "Scenario '{0}': Input '{1}' expected {2} '{3}', actual '{4}'.",
                                scenarioName, inputName, assertion.Operator, result.ExpectedDisplay, result.ActualDisplay);
                        }
                        break;
                    }

                case ScenarioAssertionType.ExpectedEvent:
                    {
                        string expectedEvent = assertion.Expected != null && !string.IsNullOrEmpty(Convert.ToString(assertion.Expected, CultureInfo.InvariantCulture))
                            ? Convert.ToString(assertion.Expected, CultureInfo.InvariantCulture)
                            : (assertion.Target ?? string.Empty);

                        bool found = false;
                        for (int i = 0; i < timeline.Count; i++)
                        {
                            var entry = timeline[i];
                            if (entry == null) continue;
                            if ((entry.Kind == ExecutionEventKind.EventTriggered ||
                                 entry.Kind == ExecutionEventKind.ReportedEvent ||
                                 entry.Kind == ExecutionEventKind.PointerEvent ||
                                 entry.Kind == ExecutionEventKind.KeyboardEvent) &&
                                string.Equals(entry.Name, expectedEvent, StringComparison.OrdinalIgnoreCase))
                            {
                                found = true;
                                break;
                            }
                        }
                        if (!found)
                        {
                            var hist = session.Runtime.GetEventHistory();
                            for (int i = 0; i < hist.Count; i++)
                            {
                                if (string.Equals(hist[i], expectedEvent, StringComparison.OrdinalIgnoreCase) ||
                                    string.Equals(hist[i], "Trigger:" + expectedEvent, StringComparison.OrdinalIgnoreCase))
                                {
                                    found = true;
                                    break;
                                }
                            }
                        }
                        result.Passed = found;
                        result.ExpectedDisplay = expectedEvent;
                        result.ActualDisplay = found ? expectedEvent : "<not observed>";
                        if (!found)
                        {
                            result.ErrorMessage = string.Format(
                                "Scenario '{0}': Expected event '{1}' was never observed.",
                                scenarioName, expectedEvent);
                        }
                        break;
                    }

                case ScenarioAssertionType.ExpectedTransition:
                    {
                        string fromState = assertion.Target ?? string.Empty;
                        string toState = assertion.Expected != null ? Convert.ToString(assertion.Expected, CultureInfo.InvariantCulture) : string.Empty;
                        string expectedPair = string.IsNullOrEmpty(fromState)
                            ? toState
                            : string.Format("{0} -> {1}", fromState, toState);

                        bool found = false;
                        string observedTransitions = string.Empty;
                        var seen = new List<string>();
                        for (int i = 0; i < timeline.Count; i++)
                        {
                            var entry = timeline[i];
                            if (entry == null) continue;
                            if (entry.Kind == ExecutionEventKind.TransitionStarted || entry.Kind == ExecutionEventKind.TransitionCompleted)
                            {
                                if (!seen.Contains(entry.Name)) seen.Add(entry.Name);
                                if (string.IsNullOrEmpty(fromState))
                                {
                                    if (entry.Name.EndsWith("-> " + toState, StringComparison.OrdinalIgnoreCase))
                                    {
                                        found = true;
                                        break;
                                    }
                                }
                                else if (string.Equals(entry.Name, expectedPair, StringComparison.OrdinalIgnoreCase))
                                {
                                    found = true;
                                    break;
                                }
                            }
                        }
                        observedTransitions = seen.Count > 0 ? string.Join(", ", seen.ToArray()) : "<none>";
                        result.Passed = found;
                        result.ExpectedDisplay = expectedPair;
                        result.ActualDisplay = found ? expectedPair : observedTransitions;
                        if (!found)
                        {
                            result.ErrorMessage = string.Format(
                                "Scenario '{0}': Expected transition '{1}' did not occur (observed: {2}).",
                                scenarioName, expectedPair, observedTransitions);
                        }
                        break;
                    }

                case ScenarioAssertionType.AnimationCompleted:
                    {
                        string targetName = assertion.Target ?? string.Empty;
                        bool completed = false;
                        for (int i = 0; i < timeline.Count; i++)
                        {
                            var entry = timeline[i];
                            if (entry != null && entry.Kind == ExecutionEventKind.AnimationCompleted)
                            {
                                if (string.IsNullOrEmpty(targetName) ||
                                    string.Equals(entry.Source, targetName, StringComparison.OrdinalIgnoreCase) ||
                                    string.Equals(entry.Name, targetName, StringComparison.OrdinalIgnoreCase))
                                {
                                    completed = true;
                                    break;
                                }
                            }
                        }
                        if (!completed && snap.IsFinished &&
                            (string.IsNullOrEmpty(targetName) || string.Equals(snap.ActiveState, targetName, StringComparison.OrdinalIgnoreCase)))
                        {
                            completed = true;
                        }
                        result.Passed = completed;
                        result.ExpectedDisplay = string.IsNullOrEmpty(targetName) ? "Completed" : (targetName + " Completed");
                        result.ActualDisplay = completed ? "Completed" : ("In Progress (" + snap.ActiveState + ")");
                        if (!completed)
                        {
                            result.ErrorMessage = string.Format(
                                "Scenario '{0}': Animation '{1}' did not complete (active state: '{2}').",
                                scenarioName, string.IsNullOrEmpty(targetName) ? snap.ActiveState : targetName, snap.ActiveState);
                        }
                        break;
                    }

                case ScenarioAssertionType.NoRuntimeError:
                    {
                        var runtimeErrors = session.Runtime.GetRuntimeErrors();
                        int timelineErrors = 0;
                        for (int i = 0; i < timeline.Count; i++)
                        {
                            if (timeline[i] != null && timeline[i].Kind == ExecutionEventKind.RuntimeError)
                                timelineErrors++;
                        }
                        bool ok = runtimeErrors.Count == 0 && timelineErrors == 0;
                        result.Passed = ok;
                        result.ExpectedDisplay = "0 errors";
                        result.ActualDisplay = ok ? "0 errors" : string.Format("{0} error(s)", Math.Max(runtimeErrors.Count, timelineErrors));
                        if (!ok)
                        {
                            result.ErrorMessage = string.Format(
                                "Scenario '{0}': Runtime error(s) detected: {1}",
                                scenarioName,
                                runtimeErrors.Count > 0 ? string.Join("; ", new List<string>(runtimeErrors).ToArray()) : "See event timeline.");
                        }
                        break;
                    }
            }

            return result;
        }

        public static bool CompareRuntimeReports(ScenarioRunReport reportA, ScenarioRunReport reportB, out string diffSummary)
        {
            if (reportA == null || reportB == null)
            {
                diffSummary = "One or both reports are null.";
                return false;
            }
            var diffs = new List<string>();
            if (reportA.Passed != reportB.Passed)
            {
                diffs.Add(string.Format("Pass status differs ({0}: {1} vs {2}: {3})",
                    reportA.RuntimeSource, reportA.Passed, reportB.RuntimeSource, reportB.Passed));
            }
            if (!string.Equals(reportA.FinalState, reportB.FinalState, StringComparison.OrdinalIgnoreCase))
            {
                diffs.Add(string.Format("Final state differs ('{0}' vs '{1}')", reportA.FinalState, reportB.FinalState));
            }
            if (reportA.PassedAssertions != reportB.PassedAssertions || reportA.FailedAssertions != reportB.FailedAssertions)
            {
                diffs.Add(string.Format("Assertion counts differ ({0}/{1} vs {2}/{3})",
                    reportA.PassedAssertions, reportA.FailedAssertions, reportB.PassedAssertions, reportB.FailedAssertions));
            }
            diffSummary = diffs.Count == 0 ? "Exact runtime behaviour match." : string.Join("; ", diffs.ToArray());
            return diffs.Count == 0;
        }

        private static bool CompareValues(object actualObj, object expectedObj, AssertionComparisonOp op)
        {
            if (actualObj is bool)
            {
                bool aBool = (bool)actualObj;
                bool eBool;
                if (expectedObj is bool) eBool = (bool)expectedObj;
                else
                {
                    string s = Convert.ToString(expectedObj, CultureInfo.InvariantCulture);
                    if (!bool.TryParse(s, out eBool))
                    {
                        double num;
                        eBool = double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out num) && num > 0.5;
                    }
                }
                return op == AssertionComparisonOp.NotEquals ? (aBool != eBool) : (aBool == eBool);
            }

            double aNum, eNum;
            if (double.TryParse(Convert.ToString(actualObj, CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out aNum) &&
                double.TryParse(Convert.ToString(expectedObj, CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out eNum))
            {
                const double eps = 1e-4;
                switch (op)
                {
                    case AssertionComparisonOp.Equals: return Math.Abs(aNum - eNum) <= eps;
                    case AssertionComparisonOp.NotEquals: return Math.Abs(aNum - eNum) > eps;
                    case AssertionComparisonOp.GreaterThan: return aNum > eNum + eps;
                    case AssertionComparisonOp.LessThan: return aNum < eNum - eps;
                }
            }

            string aStr = Convert.ToString(actualObj, CultureInfo.InvariantCulture) ?? string.Empty;
            string eStr = Convert.ToString(expectedObj, CultureInfo.InvariantCulture) ?? string.Empty;
            switch (op)
            {
                case AssertionComparisonOp.Equals: return string.Equals(aStr, eStr, StringComparison.OrdinalIgnoreCase);
                case AssertionComparisonOp.NotEquals: return !string.Equals(aStr, eStr, StringComparison.OrdinalIgnoreCase);
                case AssertionComparisonOp.Contains: return aStr.IndexOf(eStr, StringComparison.OrdinalIgnoreCase) >= 0;
                default: return string.Equals(aStr, eStr, StringComparison.OrdinalIgnoreCase);
            }
        }
    }
}
