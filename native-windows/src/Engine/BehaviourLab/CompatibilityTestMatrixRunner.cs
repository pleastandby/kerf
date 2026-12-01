using System;
using System.Collections.Generic;
using Kerf.Model;

namespace Kerf.Engine.BehaviourLab
{
    public static class CompatibilityTestMatrixRunner
    {
        public static List<TestConfiguration> BuildDefaultConfigurations(TestConfiguration baseConfig = null)
        {
            TestConfiguration seed = baseConfig != null ? baseConfig.Clone() : new TestConfiguration();
            var list = new List<TestConfiguration>();

            var desktop = seed.Clone();
            desktop.Name = "Desktop 1280x720 (1.0x)";
            desktop.ViewportWidth = 1280.0;
            desktop.ViewportHeight = 720.0;
            desktop.PlaybackSpeed = 1.0;
            desktop.ReducedMotion = false;
            list.Add(desktop);

            var tablet = seed.Clone();
            tablet.Name = "Tablet 768x1024 (1.0x)";
            tablet.ViewportWidth = 768.0;
            tablet.ViewportHeight = 1024.0;
            tablet.PlaybackSpeed = 1.0;
            tablet.ReducedMotion = false;
            list.Add(tablet);

            var mobile = seed.Clone();
            mobile.Name = "Mobile 375x667 (1.0x)";
            mobile.ViewportWidth = 375.0;
            mobile.ViewportHeight = 667.0;
            mobile.PlaybackSpeed = 1.0;
            mobile.ReducedMotion = false;
            list.Add(mobile);

            var slow = seed.Clone();
            slow.Name = "Slow Speed (0.5x)";
            slow.PlaybackSpeed = 0.5;
            slow.ReducedMotion = false;
            list.Add(slow);

            var fast = seed.Clone();
            fast.Name = "Fast Speed (2.0x)";
            fast.PlaybackSpeed = 2.0;
            fast.ReducedMotion = false;
            list.Add(fast);

            var reduced = seed.Clone();
            reduced.Name = "Reduced Motion";
            reduced.PlaybackSpeed = 1.0;
            reduced.ReducedMotion = true;
            list.Add(reduced);

            return list;
        }

        public static CompatibilityMatrixReport RunMatrix(
            KerfDocument document,
            BehaviourScenario scenario,
            IEnumerable<TestConfiguration> configurations = null,
            bool includeRepeatedAndUnexpected = true)
        {
            if (document == null) throw new ArgumentNullException("document");
            if (scenario == null) throw new ArgumentNullException("scenario");

            var matrix = new CompatibilityMatrixReport
            {
                ScenarioId = scenario.Id,
                ScenarioName = scenario.Name
            };

            var configs = configurations != null
                ? new List<TestConfiguration>(configurations)
                : BuildDefaultConfigurations(scenario.Configuration);

            for (int i = 0; i < configs.Count; i++)
            {
                if (configs[i] == null) continue;
                var report = BehaviourScenarioRunner.RunScenario(document, scenario, configs[i], RuntimeExecutionSource.EditorPreview);
                matrix.VariantReports.Add(report);
            }

            if (includeRepeatedAndUnexpected)
            {
                // Repeated interaction stress variant: resets and executes scenario twice back-to-back
                var repeatedScenario = scenario.Clone(true);
                repeatedScenario.Actions.Add(new ScenarioAction(ScenarioActionType.ResetSimulation));
                if (scenario.Actions != null)
                {
                    for (int a = 0; a < scenario.Actions.Count; a++)
                    {
                        if (scenario.Actions[a] != null) repeatedScenario.Actions.Add(scenario.Actions[a].Clone());
                    }
                }
                var repeatedConfig = (scenario.Configuration != null ? scenario.Configuration.Clone() : new TestConfiguration());
                repeatedConfig.Name = "Repeated Sequence (2x)";
                matrix.VariantReports.Add(BehaviourScenarioRunner.RunScenario(document, repeatedScenario, repeatedConfig, RuntimeExecutionSource.EditorPreview));

                // Unexpected event sequence resilience check (fires unmapped key/pointer events before normal flow;
                // ensures runtime does not crash or throw errors when receiving unrelated input)
                var unexpectedScenario = scenario.Clone(true);
                var unexpectedPrepend = new List<ScenarioAction>();
                var keyAct = new ScenarioAction(ScenarioActionType.KeyInput);
                keyAct.SetParam("key", "Escape");
                unexpectedPrepend.Add(keyAct);
                var semAct = new ScenarioAction(ScenarioActionType.SemanticAction);
                semAct.SetParam("action", "UnexpectedProbe");
                unexpectedPrepend.Add(semAct);
                unexpectedPrepend.AddRange(unexpectedScenario.Actions);
                unexpectedScenario.Actions = unexpectedPrepend;
                var unexpectedConfig = (scenario.Configuration != null ? scenario.Configuration.Clone() : new TestConfiguration());
                unexpectedConfig.Name = "Unexpected Events Prefix";
                matrix.VariantReports.Add(BehaviourScenarioRunner.RunScenario(document, unexpectedScenario, unexpectedConfig, RuntimeExecutionSource.EditorPreview));
            }

            return matrix;
        }
    }
}
