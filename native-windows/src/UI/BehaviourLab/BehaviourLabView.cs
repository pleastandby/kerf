using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Kerf.Engine.Animation;
using Kerf.Engine.BehaviourLab;
using Kerf.IO;
using Kerf.Model;
using Microsoft.Win32;

namespace Kerf.UI.BehaviourLab
{
    public class BehaviourLabView : UserControl
    {
        private readonly BehaviourSession _session = new BehaviourSession();
        private KerfDocument _sourceDocument;
        private Action _markDocumentDirty;

        private DispatcherTimer _simTimer;
        private DateTime _lastTickUtc = DateTime.MinValue;
        private bool _isLivePlaying = false;

        private BehaviourLabPreviewHost _previewHost;
        private BehaviourScenario _selectedScenario;
        private int _stepExecutionIndex = 0;

        private readonly List<ScenarioRunReport> _lastReports = new List<ScenarioRunReport>();
        private CompatibilityMatrixReport _lastMatrixReport;
        private string _timelineFilter = "All";
        private int _activeRightTab = 0; // 0=Inspector, 1=Results, 2=Compatibility

        // Top controls
        private TextBlock _playBtnText;
        private Border _recBtn;
        private TextBlock _recBtnText;
        private TextBlock _speedBtnText;
        private Border _reducedMotionBtn;
        private TextBlock _reducedMotionText;
        private TextBlock _replayStatusText;
        private TextBlock _sourceBadgeText;
        private TextBlock _viewportHudText;
        private TextBlock _zoomText;
        private TextBox _vpWidthBox;
        private TextBox _vpHeightBox;

        // Left panel
        private StackPanel _scenarioListStack;
        private StackPanel _scenarioBuilderStack;
        private TextBox _scenarioNameBox;
        private ComboBox _addActionTypeCombo;
        private StackPanel _addActionParamsPanel;
        private ComboBox _addAssertTypeCombo;
        private StackPanel _addAssertParamsPanel;

        // Bottom timeline
        private StackPanel _timelineStack;
        private ScrollViewer _timelineScroll;
        private readonly Dictionary<string, Border> _timelineFilterButtons = new Dictionary<string, Border>(StringComparer.OrdinalIgnoreCase);

        // Right panel
        private readonly List<Border> _rightTabButtons = new List<Border>();
        private ScrollViewer _rightInspectorScroll;
        private StackPanel _stateInspectorStack;
        private StackPanel _testResultsStack;
        private StackPanel _compatibilityStack;

        public BehaviourSession Session
        {
            get { return _session; }
        }

        public BehaviourLabView()
        {
            Background = KerfBrand.AppBackgroundBrush;
            FontFamily = KerfBrand.UiFontFamily;
            FontSize = 12;
            Focusable = true;

            _session.StateUpdated += (s, e) => OnSessionStateUpdated();
            _session.Recorder.EntryRecorded += (s, entry) => AppendTimelineRow(entry);
            _session.Recorder.HistoryCleared += (s, e) => RebuildTimeline();

            BuildUI();
        }

        public void AttachDocument(KerfDocument doc, Action markDirtyCallback)
        {
            _sourceDocument = doc;
            _markDocumentDirty = markDirtyCallback;
            if (_sourceDocument != null && _sourceDocument.BehaviourLab == null)
            {
                _sourceDocument.BehaviourLab = new BehaviourLabData();
            }

            StopLiveSimulation();
            _stepExecutionIndex = 0;

            if (_sourceDocument != null)
            {
                var config = GetInitialConfigFromDocument(_sourceDocument);
                _session.LoadDocument(_sourceDocument, config, RuntimeExecutionSource.EditorPreview);
                if (_previewHost != null) _previewHost.AttachSession(_session);

                if (_sourceDocument.BehaviourLab.Scenarios.Count > 0)
                {
                    if (_selectedScenario == null || !_sourceDocument.BehaviourLab.Scenarios.Contains(_selectedScenario))
                        _selectedScenario = _sourceDocument.BehaviourLab.Scenarios[0];
                }
                else
                {
                    _selectedScenario = null;
                }
            }

            RefreshAllUI();
        }

        public void OnDeactivated()
        {
            StopLiveSimulation();
        }

        private TestConfiguration GetInitialConfigFromDocument(KerfDocument doc)
        {
            var cfg = new TestConfiguration();
            if (doc != null)
            {
                var page = doc.GetActivePage();
                if (page != null && page.Layers != null)
                {
                    for (int i = 0; i < page.Layers.Count; i++)
                    {
                        var l = page.Layers[i];
                        if (l != null && l.Type == ElementType.Frame && l.Width > 0 && l.Height > 0)
                        {
                            cfg.ViewportWidth = l.Width;
                            cfg.ViewportHeight = l.Height;
                            break;
                        }
                    }
                }
            }
            return cfg;
        }

        private void BuildUI()
        {
            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(42) }); // Top Lab Bar
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Body

            var topBar = CreateTopControlBar();
            Grid.SetRow(topBar, 0);
            root.Children.Add(topBar);

            var bodyGrid = new Grid();
            bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) }); // Left: Scenarios
            bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // Center: Viewport + Timeline
            bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(330) }); // Right: State / Results / Compatibility

            var leftPanel = CreateLeftScenarioPanel();
            Grid.SetColumn(leftPanel, 0);
            bodyGrid.Children.Add(leftPanel);

            var centerGrid = new Grid();
            centerGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            centerGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(210) });

            var viewportArea = CreatePreviewViewportArea();
            Grid.SetRow(viewportArea, 0);
            centerGrid.Children.Add(viewportArea);

            var timelineArea = CreateEventTimelinePanel();
            Grid.SetRow(timelineArea, 1);
            centerGrid.Children.Add(timelineArea);

            Grid.SetColumn(centerGrid, 1);
            bodyGrid.Children.Add(centerGrid);

            var rightPanel = CreateRightTabbedPanel();
            Grid.SetColumn(rightPanel, 2);
            bodyGrid.Children.Add(rightPanel);

            Grid.SetRow(bodyGrid, 1);
            root.Children.Add(bodyGrid);

            Content = root;
        }

        #region Top Control Bar

        private FrameworkElement CreateTopControlBar()
        {
            var bar = new Border
            {
                Background = KerfBrand.FigmaPanelBrush,
                BorderBrush = KerfBrand.FigmaBorderBrush,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(10, 0, 10, 0)
            };

            var dock = new DockPanel { LastChildFill = false };

            // Left: Sim Transport + Speed + Reduced Motion
            var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            var playBtn = CreatePillButton("▶ Play", true, TogglePlayPause, out _playBtnText);
            left.Children.Add(playBtn);

            left.Children.Add(CreateToolbarButton("⏹ Reset", ResetSimulation));
            left.Children.Add(CreateToolbarButton("↻ Restart", () => _session.RestartAnimation()));
            left.Children.Add(CreateToolbarButton("⏭ +1f", () =>
            {
                StopLiveSimulation();
                _session.Step(1.0 / 60.0);
            }));

            TextBlock speedTxt;
            var speedBtn = CreatePillButton("1.0x", false, CycleSpeed, out speedTxt);
            _speedBtnText = speedTxt;
            speedBtn.Margin = new Thickness(6, 0, 0, 0);
            left.Children.Add(speedBtn);

            _reducedMotionBtn = CreatePillButton("Reduced Motion: Off", false, ToggleReducedMotion, out _reducedMotionText);
            _reducedMotionBtn.Margin = new Thickness(6, 0, 0, 0);
            left.Children.Add(_reducedMotionBtn);

            DockPanel.SetDock(left, Dock.Left);
            dock.Children.Add(left);

            // Center-ish: Time-Travel Debugger
            var center = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(14, 0, 0, 0)
            };

            _recBtn = CreatePillButton("● Rec", false, ToggleRecording, out _recBtnText);
            UpdateRecButtonVisual();
            center.Children.Add(_recBtn);

            center.Children.Add(CreateToolbarButton("⏮", () =>
            {
                StopLiveSimulation();
                _session.SeekToEntryIndex(0);
            }, "Jump to start"));
            center.Children.Add(CreateToolbarButton("◀ Prev", () =>
            {
                StopLiveSimulation();
                _session.StepBackward();
            }, "Previous recorded step"));
            center.Children.Add(CreateToolbarButton("Next ▶", () =>
            {
                StopLiveSimulation();
                _session.StepForward();
            }, "Next recorded step"));
            center.Children.Add(CreateToolbarButton("⏯ Replay", () =>
            {
                StopLiveSimulation();
                _session.ReplayFromStart();
            }, "Deterministic replay from start"));

            _replayStatusText = new TextBlock
            {
                Text = "Live",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = KerfBrand.MintBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0)
            };
            center.Children.Add(_replayStatusText);

            DockPanel.SetDock(center, Dock.Left);
            dock.Children.Add(center);

            // Right: Source & Cross-Runtime Export Verification
            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            var sourceBadge = new Border
            {
                Background = KerfBrand.FigmaCardBrush,
                BorderBrush = KerfBrand.FigmaBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(0, 0, 6, 0)
            };
            _sourceBadgeText = new TextBlock
            {
                Text = "Runtime: Editor Preview",
                FontSize = 10.5,
                Foreground = KerfBrand.TextMutedBrush
            };
            sourceBadge.Child = _sourceBadgeText;
            right.Children.Add(sourceBadge);

            right.Children.Add(CreateToolbarButton("Sync Doc", SyncFromEditorDocument, "Reload latest changes from Editor"));
            right.Children.Add(CreateToolbarButton("Load .kerf/.kfx", LoadExternalPackageDialog, "Load exported .kerf or .kfx into Behaviour Lab"));

            TextBlock verifyTxt;
            var verifyBtn = CreatePillButton("Verify Exported", true, VerifyAgainstExportedRuntimes, out verifyTxt);
            verifyBtn.Margin = new Thickness(6, 0, 0, 0);
            verifyBtn.ToolTip = "Export current project to .kerf and .kfx, run scenarios independently, and compare parity";
            right.Children.Add(verifyBtn);

            DockPanel.SetDock(right, Dock.Right);
            dock.Children.Add(right);

            bar.Child = dock;
            return bar;
        }

        #endregion

        #region Left Scenario Panel & Builder

        private FrameworkElement CreateLeftScenarioPanel()
        {
            var border = new Border
            {
                Background = KerfBrand.FigmaPanelBrush,
                BorderBrush = KerfBrand.FigmaBorderBrush,
                BorderThickness = new Thickness(0, 0, 1, 0)
            };

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(220) }); // Scenario list
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Scenario builder

            // Top: Scenario list
            var listSection = new Grid();
            listSection.RowDefinitions.Add(new RowDefinition { Height = new GridLength(34) });
            listSection.RowDefinitions.Add(new RowDefinition { Height = new GridLength(30) });
            listSection.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var header = new DockPanel { LastChildFill = false, Margin = new Thickness(10, 6, 10, 2) };
            var title = new TextBlock
            {
                Text = "SCENARIOS",
                FontSize = 10.5,
                FontWeight = FontWeights.Bold,
                Foreground = KerfBrand.TextMutedBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(title, Dock.Left);
            header.Children.Add(title);

            var crudStack = new StackPanel { Orientation = Orientation.Horizontal };
            crudStack.Children.Add(CreateMiniIconBtn("+ New", CreateNewScenario));
            crudStack.Children.Add(CreateMiniIconBtn("Dup", DuplicateSelectedScenario));
            crudStack.Children.Add(CreateMiniIconBtn("Del", DeleteSelectedScenario));
            crudStack.Children.Add(CreateMiniIconBtn("↑", () => MoveSelectedScenario(-1)));
            crudStack.Children.Add(CreateMiniIconBtn("↓", () => MoveSelectedScenario(1)));
            DockPanel.SetDock(crudStack, Dock.Right);
            header.Children.Add(crudStack);
            Grid.SetRow(header, 0);
            listSection.Children.Add(header);

            var runBar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 0, 10, 4) };
            TextBlock runOneTxt;
            var runOneBtn = CreatePillButton("▶ Run", true, RunSelectedScenario, out runOneTxt);
            runOneBtn.Padding = new Thickness(8, 2, 8, 2);
            runBar.Children.Add(runOneBtn);
            runBar.Children.Add(CreateToolbarButton("Run Checked", RunSelectedScenariosBatch));
            runBar.Children.Add(CreateToolbarButton("Run All", RunAllScenarios));
            Grid.SetRow(runBar, 1);
            listSection.Children.Add(runBar);

            var listScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            _scenarioListStack = new StackPanel { Margin = new Thickness(8, 2, 8, 6) };
            listScroll.Content = _scenarioListStack;
            Grid.SetRow(listScroll, 2);
            listSection.Children.Add(listScroll);

            var listBorder = new Border
            {
                BorderBrush = KerfBrand.FigmaBorderBrush,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = listSection
            };
            Grid.SetRow(listBorder, 0);
            grid.Children.Add(listBorder);

            // Bottom: Visual Scenario Builder
            var builderScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            _scenarioBuilderStack = new StackPanel { Margin = new Thickness(10, 8, 10, 12) };
            builderScroll.Content = _scenarioBuilderStack;
            Grid.SetRow(builderScroll, 1);
            grid.Children.Add(builderScroll);

            border.Child = grid;
            return border;
        }

        #endregion

        #region Center Preview Viewport & Event Timeline

        private FrameworkElement CreatePreviewViewportArea()
        {
            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(36) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            // Viewport Toolbar
            var toolbar = new Border
            {
                Background = KerfBrand.FigmaCardBrush,
                BorderBrush = KerfBrand.FigmaBorderBrush,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(10, 0, 10, 0)
            };

            var dock = new DockPanel { LastChildFill = false };

            var vpLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            vpLeft.Children.Add(new TextBlock
            {
                Text = "Viewport",
                FontSize = 11,
                Foreground = KerfBrand.TextMutedBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            });

            var presetCombo = KerfBrand.CreateDarkComboBox(132, 24);
            presetCombo.FontSize = 11;
            presetCombo.Items.Add("Artboard");
            presetCombo.Items.Add("1280 x 720");
            presetCombo.Items.Add("768 x 1024");
            presetCombo.Items.Add("375 x 667");
            presetCombo.SelectedIndex = 0;
            presetCombo.SelectionChanged += (s, e) =>
            {
                var sel = presetCombo.SelectedItem as string;
                if (sel == "1280 x 720") ApplyViewportSize(1280, 720);
                else if (sel == "768 x 1024") ApplyViewportSize(768, 1024);
                else if (sel == "375 x 667") ApplyViewportSize(375, 667);
                else if (_sourceDocument != null)
                {
                    var cfg = GetInitialConfigFromDocument(_sourceDocument);
                    ApplyViewportSize(cfg.ViewportWidth, cfg.ViewportHeight);
                }
            };
            vpLeft.Children.Add(presetCombo);

            _vpWidthBox = KerfBrand.CreateDarkRoundedTextBox("800", 52, 24, 5);
            _vpWidthBox.FontSize = 11;
            _vpWidthBox.Margin = new Thickness(6, 0, 2, 0);
            _vpHeightBox = KerfBrand.CreateDarkRoundedTextBox("600", 52, 24, 5);
            _vpHeightBox.FontSize = 11;
            _vpHeightBox.Margin = new Thickness(2, 0, 4, 0);
            vpLeft.Children.Add(_vpWidthBox);
            vpLeft.Children.Add(new TextBlock { Text = "×", Foreground = KerfBrand.TextMutedBrush, VerticalAlignment = VerticalAlignment.Center });
            vpLeft.Children.Add(_vpHeightBox);
            vpLeft.Children.Add(CreateMiniIconBtn("Apply", () =>
            {
                double w, h;
                if (double.TryParse(_vpWidthBox.Text, NumberStyles.Any, CultureInfo.InvariantCulture, out w) &&
                    double.TryParse(_vpHeightBox.Text, NumberStyles.Any, CultureInfo.InvariantCulture, out h) &&
                    w > 10 && h > 10)
                {
                    ApplyViewportSize(w, h);
                }
            }));

            DockPanel.SetDock(vpLeft, Dock.Left);
            dock.Children.Add(vpLeft);

            // Right: Zoom + HUD State Pill
            var vpRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _viewportHudText = new TextBlock
            {
                Text = "State: Entry",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = KerfBrand.MintBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0)
            };
            vpRight.Children.Add(_viewportHudText);

            vpRight.Children.Add(CreateMiniIconBtn("-", () => { if (_previewHost != null) _previewHost.SetZoom(_previewHost.ZoomScale * 0.85); }));
            _zoomText = new TextBlock
            {
                Text = "100%",
                FontSize = 11,
                Foreground = KerfBrand.TextMutedBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 4, 0)
            };
            vpRight.Children.Add(_zoomText);
            vpRight.Children.Add(CreateMiniIconBtn("+", () => { if (_previewHost != null) _previewHost.SetZoom(_previewHost.ZoomScale * 1.15); }));
            vpRight.Children.Add(CreateMiniIconBtn("Fit", () => { if (_previewHost != null) _previewHost.FitToView(); }));

            DockPanel.SetDock(vpRight, Dock.Right);
            dock.Children.Add(vpRight);

            toolbar.Child = dock;
            Grid.SetRow(toolbar, 0);
            grid.Children.Add(toolbar);

            // Preview Host
            _previewHost = new BehaviourLabPreviewHost();
            _previewHost.ViewportChanged += (s, e) =>
            {
                if (_zoomText != null && _previewHost != null)
                    _zoomText.Text = string.Format("{0:0}%", _previewHost.ZoomScale * 100.0);
            };
            _previewHost.PreviewKeyDown += (s, e) =>
            {
                if (_session != null && !(e.OriginalSource is TextBox))
                {
                    Key k = e.Key == Key.System ? e.SystemKey : e.Key;
                    _session.DispatchKeyDown(k.ToString());
                    _previewHost.RefreshScene();
                }
            };
            _previewHost.TextInput += (s, e) =>
            {
                if (_session != null && !string.IsNullOrEmpty(e.Text) && !(e.OriginalSource is TextBox))
                {
                    _session.DispatchTextInput(e.Text);
                    _previewHost.RefreshScene();
                }
            };

            Grid.SetRow(_previewHost, 1);
            grid.Children.Add(_previewHost);

            return grid;
        }

        private FrameworkElement CreateEventTimelinePanel()
        {
            var border = new Border
            {
                Background = KerfBrand.FigmaPanelBrush,
                BorderBrush = KerfBrand.FigmaBorderBrush,
                BorderThickness = new Thickness(0, 1, 0, 0)
            };

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(32) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var header = new DockPanel { LastChildFill = false, Margin = new Thickness(10, 0, 10, 0) };
            var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(new TextBlock
            {
                Text = "EVENT TIMELINE",
                FontSize = 10.5,
                FontWeight = FontWeights.Bold,
                Foreground = KerfBrand.TextMutedBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            });

            string[] filters = { "All", "Transitions", "Inputs", "Interactions", "Animations", "Errors" };
            for (int i = 0; i < filters.Length; i++)
            {
                string f = filters[i];
                TextBlock txt;
                var btn = CreatePillButton(f, f == _timelineFilter, () => SetTimelineFilter(f), out txt);
                btn.Padding = new Thickness(7, 2, 7, 2);
                btn.Margin = new Thickness(0, 0, 4, 0);
                _timelineFilterButtons[f] = btn;
                left.Children.Add(btn);
            }

            DockPanel.SetDock(left, Dock.Left);
            header.Children.Add(left);

            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            right.Children.Add(CreateMiniIconBtn("Clear", () => _session.Recorder.Clear()));
            DockPanel.SetDock(right, Dock.Right);
            header.Children.Add(right);

            Grid.SetRow(header, 0);
            grid.Children.Add(header);

            _timelineScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Background = KerfBrand.FigmaCanvasBrush
            };
            _timelineStack = new StackPanel { Margin = new Thickness(6, 4, 6, 4) };
            _timelineScroll.Content = _timelineStack;
            Grid.SetRow(_timelineScroll, 1);
            grid.Children.Add(_timelineScroll);

            border.Child = grid;
            return border;
        }

        #endregion

        #region Right Panel (State Inspector | Test Results | Compatibility)

        private FrameworkElement CreateRightTabbedPanel()
        {
            var border = new Border
            {
                Background = KerfBrand.FigmaPanelBrush,
                BorderBrush = KerfBrand.FigmaBorderBrush,
                BorderThickness = new Thickness(1, 0, 0, 0)
            };

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(36) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var tabBar = new Border
            {
                Background = KerfBrand.FigmaCardBrush,
                BorderBrush = KerfBrand.FigmaBorderBrush,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(8, 4, 8, 4)
            };
            var tabStack = new StackPanel { Orientation = Orientation.Horizontal };
            string[] tabTitles = { "State Inspector", "Test Results", "Compatibility" };
            for (int i = 0; i < tabTitles.Length; i++)
            {
                int idx = i;
                TextBlock txt;
                var btn = CreatePillButton(tabTitles[i], i == _activeRightTab, () => SwitchRightTab(idx), out txt);
                btn.Margin = new Thickness(0, 0, 6, 0);
                _rightTabButtons.Add(btn);
                tabStack.Children.Add(btn);
            }
            tabBar.Child = tabStack;
            Grid.SetRow(tabBar, 0);
            grid.Children.Add(tabBar);

            _rightInspectorScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };

            var hostStack = new StackPanel { Margin = new Thickness(10, 8, 10, 12) };
            _stateInspectorStack = new StackPanel();
            _testResultsStack = new StackPanel { Visibility = Visibility.Collapsed };
            _compatibilityStack = new StackPanel { Visibility = Visibility.Collapsed };
            hostStack.Children.Add(_stateInspectorStack);
            hostStack.Children.Add(_testResultsStack);
            hostStack.Children.Add(_compatibilityStack);
            _rightInspectorScroll.Content = hostStack;

            Grid.SetRow(_rightInspectorScroll, 1);
            grid.Children.Add(_rightInspectorScroll);

            border.Child = grid;
            return border;
        }

        private void SwitchRightTab(int idx)
        {
            _activeRightTab = idx;
            for (int i = 0; i < _rightTabButtons.Count; i++)
            {
                bool active = (i == idx);
                var b = _rightTabButtons[i];
                b.Background = active ? KerfBrand.MintBrush : KerfBrand.FigmaPanelBrush;
                var tb = b.Child as TextBlock;
                if (tb != null) tb.Foreground = active ? KerfBrand.TextBlackBrush : KerfBrand.TextMutedBrush;
            }
            if (_stateInspectorStack != null) _stateInspectorStack.Visibility = idx == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_testResultsStack != null) _testResultsStack.Visibility = idx == 1 ? Visibility.Visible : Visibility.Collapsed;
            if (_compatibilityStack != null) _compatibilityStack.Visibility = idx == 2 ? Visibility.Visible : Visibility.Collapsed;
        }

        #endregion

        #region Simulation Loop & Actions

        private void TogglePlayPause()
        {
            if (_isLivePlaying) StopLiveSimulation();
            else StartLiveSimulation();
        }

        private void StartLiveSimulation()
        {
            _isLivePlaying = true;
            _session.Start();
            if (_playBtnText != null) _playBtnText.Text = "⏸ Pause";
            if (_simTimer == null)
            {
                _simTimer = new DispatcherTimer(DispatcherPriority.Render);
                _simTimer.Interval = TimeSpan.FromMilliseconds(16);
                _simTimer.Tick += (s, e) =>
                {
                    if (!_isLivePlaying) return;
                    DateTime now = DateTime.UtcNow;
                    double dt = _lastTickUtc == DateTime.MinValue
                        ? (1.0 / 60.0)
                        : Math.Max(0.0, Math.Min(0.1, (now - _lastTickUtc).TotalSeconds));
                    _lastTickUtc = now;
                    _session.Step(dt);
                };
            }
            _lastTickUtc = DateTime.UtcNow;
            if (!_simTimer.IsEnabled) _simTimer.Start();
        }

        private void StopLiveSimulation()
        {
            _isLivePlaying = false;
            if (_simTimer != null && _simTimer.IsEnabled) _simTimer.Stop();
            _session.Pause();
            if (_playBtnText != null) _playBtnText.Text = "▶ Play";
        }

        private void ResetSimulation()
        {
            StopLiveSimulation();
            _stepExecutionIndex = 0;
            _session.Reset();
            if (_previewHost != null) _previewHost.SynchronizeScene();
        }

        private void CycleSpeed()
        {
            double cur = _session.Runtime.PlaybackSpeed;
            double next = Math.Abs(cur - 1.0) < 0.05 ? 2.0 : (Math.Abs(cur - 2.0) < 0.05 ? 0.5 : 1.0);
            _session.SetPlaybackSpeed(next);
            if (_speedBtnText != null) _speedBtnText.Text = string.Format(CultureInfo.InvariantCulture, "{0:0.0}x", next);
        }

        private void ToggleReducedMotion()
        {
            bool next = !_session.Runtime.ReducedMotion;
            _session.SetReducedMotion(next);
            if (_reducedMotionText != null) _reducedMotionText.Text = next ? "Reduced Motion: On" : "Reduced Motion: Off";
            if (_reducedMotionBtn != null)
            {
                _reducedMotionBtn.Background = next ? KerfBrand.MintBrush : KerfBrand.FigmaCardBrush;
                if (_reducedMotionText != null) _reducedMotionText.Foreground = next ? KerfBrand.TextBlackBrush : KerfBrand.TextMutedBrush;
            }
        }

        private void ToggleRecording()
        {
            _session.Recorder.IsRecording = !_session.Recorder.IsRecording;
            UpdateRecButtonVisual();
        }

        private void UpdateRecButtonVisual()
        {
            if (_recBtn == null || _recBtnText == null) return;
            bool rec = _session.Recorder.IsRecording;
            _recBtn.Background = rec ? KerfBrand.FreezeBrush(new SolidColorBrush(Color.FromRgb(127, 29, 29))) : KerfBrand.FigmaCardBrush;
            _recBtn.BorderBrush = rec ? KerfBrand.FreezeBrush(new SolidColorBrush(Color.FromRgb(239, 68, 68))) : KerfBrand.FigmaBorderBrush;
            _recBtnText.Text = rec ? "● Rec On" : "○ Rec Off";
            _recBtnText.Foreground = rec ? KerfBrand.TextWhiteBrush : KerfBrand.TextMutedBrush;
        }

        private void ApplyViewportSize(double w, double h)
        {
            _session.SetViewportSize(w, h);
            if (_vpWidthBox != null) _vpWidthBox.Text = ((int)Math.Round(w)).ToString(CultureInfo.InvariantCulture);
            if (_vpHeightBox != null) _vpHeightBox.Text = ((int)Math.Round(h)).ToString(CultureInfo.InvariantCulture);
            if (_previewHost != null) _previewHost.FitToView();
        }

        private void SyncFromEditorDocument()
        {
            if (_sourceDocument != null)
            {
                AttachDocument(_sourceDocument, _markDocumentDirty);
            }
        }

        private void LoadExternalPackageDialog()
        {
            var dlg = new OpenFileDialog
            {
                Title = "Load Exported .kerf or .kfx into Behaviour Lab",
                Filter = "Kerf Packages & Projects (*.kfx;*.kerf)|*.kfx;*.kerf|KFX Runtime Package (*.kfx)|*.kfx|Kerf Project (*.kerf)|*.kerf"
            };
            if (dlg.ShowDialog() == true)
            {
                try
                {
                    StopLiveSimulation();
                    _session.LoadFile(dlg.FileName);
                    if (_previewHost != null) _previewHost.AttachSession(_session);
                    RefreshAllUI();
                }
                catch (Exception ex)
                {
                    MessageBox.Show("Failed to load file into Behaviour Lab: " + ex.Message, "Behaviour Lab", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private void VerifyAgainstExportedRuntimes()
        {
            if (_sourceDocument == null) return;
            if (_sourceDocument.BehaviourLab == null || _sourceDocument.BehaviourLab.Scenarios.Count == 0)
            {
                MessageBox.Show("Create at least one scenario before verifying exported runtime parity.", "Behaviour Lab", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string tempDir = Path.Combine(Path.GetTempPath(), "KerfBehaviourLabVerify_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(tempDir);
            string kerfPath = Path.Combine(tempDir, "verify.kerf");
            string kfxPath = Path.Combine(tempDir, "verify.kfx");

            try
            {
                StorageManager.SaveAtomic(_sourceDocument, kerfPath);
                KfxPackage.ExportPackage(_sourceDocument, kfxPath, true);

                _lastReports.Clear();
                var scenarios = _selectedScenario != null
                    ? new List<BehaviourScenario> { _selectedScenario }
                    : _sourceDocument.BehaviourLab.Scenarios;

                for (int i = 0; i < scenarios.Count; i++)
                {
                    var sc = scenarios[i];
                    if (sc == null) continue;
                    var editorReport = BehaviourScenarioRunner.RunScenario(_sourceDocument, sc, null, RuntimeExecutionSource.EditorPreview);
                    var kerfReport = BehaviourScenarioRunner.RunScenarioFromFile(kerfPath, sc);
                    var kfxReport = BehaviourScenarioRunner.RunScenarioFromFile(kfxPath, sc);

                    string diff1, diff2;
                    if (!BehaviourScenarioRunner.CompareRuntimeReports(editorReport, kerfReport, out diff1))
                        kerfReport.ErrorSummary = (string.IsNullOrEmpty(kerfReport.ErrorSummary) ? "" : kerfReport.ErrorSummary + " | ") + "Parity diff vs Editor: " + diff1;
                    if (!BehaviourScenarioRunner.CompareRuntimeReports(editorReport, kfxReport, out diff2))
                        kfxReport.ErrorSummary = (string.IsNullOrEmpty(kfxReport.ErrorSummary) ? "" : kfxReport.ErrorSummary + " | ") + "Parity diff vs Editor: " + diff2;

                    _lastReports.Add(editorReport);
                    _lastReports.Add(kerfReport);
                    _lastReports.Add(kfxReport);
                }

                RebuildTestResults();
                SwitchRightTab(1);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Runtime verification failed: " + ex.Message, "Behaviour Lab", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        #endregion

        #region Scenario CRUD & Execution

        private void CreateNewScenario()
        {
            if (_sourceDocument == null) return;
            if (_sourceDocument.BehaviourLab == null) _sourceDocument.BehaviourLab = new BehaviourLabData();

            var sc = new BehaviourScenario
            {
                Name = "Scenario " + (_sourceDocument.BehaviourLab.Scenarios.Count + 1),
                OrderIndex = _sourceDocument.BehaviourLab.Scenarios.Count,
                Configuration = GetInitialConfigFromDocument(_sourceDocument)
            };
            sc.Assertions.Add(new ScenarioAssertion(ScenarioAssertionType.NoRuntimeError, string.Empty, true, "No runtime errors"));

            _sourceDocument.BehaviourLab.Scenarios.Add(sc);
            _selectedScenario = sc;
            _stepExecutionIndex = 0;
            MarkDirty();
            RebuildScenarioList();
            RebuildScenarioBuilder();
        }

        private void DuplicateSelectedScenario()
        {
            if (_sourceDocument == null || _selectedScenario == null) return;
            var copy = _selectedScenario.Clone(false);
            copy.OrderIndex = _sourceDocument.BehaviourLab.Scenarios.Count;
            _sourceDocument.BehaviourLab.Scenarios.Add(copy);
            _selectedScenario = copy;
            MarkDirty();
            RebuildScenarioList();
            RebuildScenarioBuilder();
        }

        private void DeleteSelectedScenario()
        {
            if (_sourceDocument == null || _selectedScenario == null) return;
            _sourceDocument.BehaviourLab.Scenarios.Remove(_selectedScenario);
            _selectedScenario = _sourceDocument.BehaviourLab.Scenarios.Count > 0 ? _sourceDocument.BehaviourLab.Scenarios[0] : null;
            _stepExecutionIndex = 0;
            MarkDirty();
            RebuildScenarioList();
            RebuildScenarioBuilder();
        }

        private void MoveSelectedScenario(int delta)
        {
            if (_sourceDocument == null || _selectedScenario == null) return;
            var list = _sourceDocument.BehaviourLab.Scenarios;
            int idx = list.IndexOf(_selectedScenario);
            int target = idx + delta;
            if (idx < 0 || target < 0 || target >= list.Count) return;
            list.RemoveAt(idx);
            list.Insert(target, _selectedScenario);
            for (int i = 0; i < list.Count; i++) list[i].OrderIndex = i;
            MarkDirty();
            RebuildScenarioList();
        }

        private void RunSelectedScenario()
        {
            if (_sourceDocument == null || _selectedScenario == null) return;
            StopLiveSimulation();
            var cfg = _selectedScenario.Configuration != null ? _selectedScenario.Configuration : GetInitialConfigFromDocument(_sourceDocument);
            _session.LoadDocument(_sourceDocument, cfg, RuntimeExecutionSource.EditorPreview);
            if (_previewHost != null) _previewHost.AttachSession(_session);

            var report = BehaviourScenarioRunner.ExecuteScenarioOnSession(_session, _selectedScenario, cfg, RuntimeExecutionSource.EditorPreview);
            _lastReports.Clear();
            _lastReports.Add(report);
            _sourceDocument.BehaviourLab.LastRunReports = new List<ScenarioRunReport>(_lastReports);

            if (_previewHost != null) _previewHost.RefreshScene();
            RebuildTimeline();
            RebuildStateInspector();
            RebuildTestResults();
            SwitchRightTab(1);
        }

        private void RunSelectedScenariosBatch()
        {
            if (_sourceDocument == null || _sourceDocument.BehaviourLab == null) return;
            var selected = _sourceDocument.BehaviourLab.Scenarios.Where(s => s != null && s.IsSelected).ToList();
            if (selected.Count == 0)
            {
                MessageBox.Show("Check at least one scenario to run.", "Behaviour Lab", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            RunScenariosBatch(selected);
        }

        private void RunAllScenarios()
        {
            if (_sourceDocument == null || _sourceDocument.BehaviourLab == null) return;
            RunScenariosBatch(_sourceDocument.BehaviourLab.Scenarios);
        }

        private void RunScenariosBatch(IList<BehaviourScenario> scenarios)
        {
            StopLiveSimulation();
            _lastReports.Clear();
            var reports = BehaviourScenarioRunner.RunScenarios(_sourceDocument, scenarios, RuntimeExecutionSource.EditorPreview);
            _lastReports.AddRange(reports);
            _sourceDocument.BehaviourLab.LastRunReports = new List<ScenarioRunReport>(_lastReports);
            RebuildTestResults();
            SwitchRightTab(1);
        }

        private void RunCompatibilityMatrix()
        {
            if (_sourceDocument == null || _selectedScenario == null) return;
            StopLiveSimulation();
            _lastMatrixReport = CompatibilityTestMatrixRunner.RunMatrix(_sourceDocument, _selectedScenario, null, true);
            RebuildCompatibilityPanel();
            SwitchRightTab(2);
        }

        #endregion

        #region UI Refresh & Builders

        private void RefreshAllUI()
        {
            if (_sourceBadgeText != null)
            {
                string label = _session.SourceKind == RuntimeExecutionSource.EditorPreview
                    ? "Runtime: Editor Preview"
                    : string.Format("Runtime: {0}", Path.GetFileName(_session.SourcePath));
                _sourceBadgeText.Text = label;
            }
            if (_vpWidthBox != null) _vpWidthBox.Text = ((int)Math.Round(_session.Runtime.ViewportWidth)).ToString(CultureInfo.InvariantCulture);
            if (_vpHeightBox != null) _vpHeightBox.Text = ((int)Math.Round(_session.Runtime.ViewportHeight)).ToString(CultureInfo.InvariantCulture);
            if (_speedBtnText != null) _speedBtnText.Text = string.Format(CultureInfo.InvariantCulture, "{0:0.0}x", _session.Runtime.PlaybackSpeed);
            if (_reducedMotionText != null) _reducedMotionText.Text = _session.Runtime.ReducedMotion ? "Reduced Motion: On" : "Reduced Motion: Off";

            RebuildScenarioList();
            RebuildScenarioBuilder();
            RebuildTimeline();
            RebuildStateInspector();
            RebuildTestResults();
            RebuildCompatibilityPanel();
            UpdateHudAndReplayBadge();
        }

        private void OnSessionStateUpdated()
        {
            if (_previewHost != null) _previewHost.RefreshScene();
            UpdateHudAndReplayBadge();
            RebuildStateInspector();
            HighlightActiveTimelineRow();
        }

        private void UpdateHudAndReplayBadge()
        {
            var snap = _session.Runtime.GetRuntimeSnapshot();
            if (_viewportHudText != null)
            {
                string transPart = string.IsNullOrEmpty(snap.ActiveTransition) ? "" : (" | " + snap.ActiveTransition);
                _viewportHudText.Text = string.Format("SM: {0} | State: {1}{2}", snap.StateMachineName, snap.ActiveState, transPart);
            }
            if (_replayStatusText != null)
            {
                int total = _session.Recorder.Entries.Count;
                int cur = _session.CurrentEntryIndex;
                if (total > 0 && cur >= 0 && cur < total - 1)
                {
                    _replayStatusText.Text = string.Format("Inspecting {0}/{1}", cur + 1, total);
                    _replayStatusText.Foreground = KerfBrand.AmberBrush;
                }
                else
                {
                    _replayStatusText.Text = _isLivePlaying ? "Live Playing" : "Ready";
                    _replayStatusText.Foreground = KerfBrand.MintBrush;
                }
            }
        }

        private void RebuildScenarioList()
        {
            if (_scenarioListStack == null) return;
            _scenarioListStack.Children.Clear();
            if (_sourceDocument == null || _sourceDocument.BehaviourLab == null || _sourceDocument.BehaviourLab.Scenarios.Count == 0)
            {
                _scenarioListStack.Children.Add(new TextBlock
                {
                    Text = "No scenarios yet. Click '+ New' to build an interaction test.",
                    FontSize = 11,
                    Foreground = KerfBrand.TextMutedBrush,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(4, 8, 4, 4)
                });
                return;
            }

            foreach (var sc in _sourceDocument.BehaviourLab.Scenarios)
            {
                if (sc == null) continue;
                var scenario = sc;
                bool isSel = ReferenceEquals(scenario, _selectedScenario);

                var row = new Border
                {
                    Background = isSel ? KerfBrand.FreezeBrush(new SolidColorBrush(Color.FromArgb(40, 112, 217, 182))) : KerfBrand.FigmaCardBrush,
                    BorderBrush = isSel ? KerfBrand.MintBrush : KerfBrand.FigmaBorderBrush,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(6, 5, 6, 5),
                    Margin = new Thickness(0, 0, 0, 4),
                    Cursor = Cursors.Hand
                };

                var dock = new DockPanel { LastChildFill = true };
                var chk = new CheckBox
                {
                    IsChecked = scenario.IsSelected,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 6, 0)
                };
                chk.Checked += (s, e) => { scenario.IsSelected = true; MarkDirty(); };
                chk.Unchecked += (s, e) => { scenario.IsSelected = false; MarkDirty(); };
                DockPanel.SetDock(chk, Dock.Left);
                dock.Children.Add(chk);

                var meta = new TextBlock
                {
                    Text = string.Format("{0}s · {1}a", scenario.Actions.Count, scenario.Assertions.Count),
                    FontSize = 10,
                    Foreground = KerfBrand.TextMutedBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(6, 0, 0, 0)
                };
                DockPanel.SetDock(meta, Dock.Right);
                dock.Children.Add(meta);

                var nameTxt = new TextBlock
                {
                    Text = scenario.Name,
                    FontSize = 11.5,
                    FontWeight = isSel ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = KerfBrand.TextWhiteBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                };
                dock.Children.Add(nameTxt);

                row.Child = dock;
                row.MouseLeftButtonUp += (s, e) =>
                {
                    _selectedScenario = scenario;
                    _stepExecutionIndex = 0;
                    RebuildScenarioList();
                    RebuildScenarioBuilder();
                };
                _scenarioListStack.Children.Add(row);
            }
        }

        private void RebuildScenarioBuilder()
        {
            if (_scenarioBuilderStack == null) return;
            _scenarioBuilderStack.Children.Clear();

            if (_selectedScenario == null)
            {
                _scenarioBuilderStack.Children.Add(new TextBlock
                {
                    Text = "Select or create a scenario to edit its steps, assertions, and configuration.",
                    FontSize = 11,
                    Foreground = KerfBrand.TextMutedBrush,
                    TextWrapping = TextWrapping.Wrap
                });
                return;
            }

            var sc = _selectedScenario;

            // 1. Name & Description
            _scenarioBuilderStack.Children.Add(CreateSectionHeader("SCENARIO DETAILS"));
            _scenarioNameBox = KerfBrand.CreateDarkRoundedTextBox(sc.Name, double.NaN, 26, 5);
            _scenarioNameBox.FontSize = 11.5;
            _scenarioNameBox.TextChanged += (s, e) =>
            {
                sc.Name = _scenarioNameBox.Text;
                MarkDirty();
                RebuildScenarioList();
            };
            _scenarioBuilderStack.Children.Add(_scenarioNameBox);

            // 2. Actions list
            var actionHeader = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 10, 0, 4) };
            var actTitle = CreateSectionHeader("ACTIONS (" + sc.Actions.Count + ")");
            actTitle.Margin = new Thickness(0);
            DockPanel.SetDock(actTitle, Dock.Left);
            actionHeader.Children.Add(actTitle);

            var stepNextBtn = CreateMiniIconBtn("▶ Step #" + (Math.Min(_stepExecutionIndex + 1, Math.Max(1, sc.Actions.Count))), () =>
            {
                if (sc.Actions.Count == 0) return;
                if (_stepExecutionIndex >= sc.Actions.Count) _stepExecutionIndex = 0;
                if (_stepExecutionIndex == 0)
                {
                    _session.LoadDocument(_sourceDocument, sc.Configuration, RuntimeExecutionSource.EditorPreview);
                    _session.Start();
                }
                string err;
                BehaviourScenarioRunner.ExecuteAction(_session, sc.Actions[_stepExecutionIndex], sc.Configuration, sc.Name, _stepExecutionIndex, out err);
                _stepExecutionIndex++;
                if (!string.IsNullOrEmpty(err))
                {
                    _session.Recorder.RecordCustomEntry(ExecutionEventKind.RuntimeError, "StepRunner", "StepError", err);
                }
                RebuildScenarioBuilder();
            });
            DockPanel.SetDock(stepNextBtn, Dock.Right);
            actionHeader.Children.Add(stepNextBtn);
            _scenarioBuilderStack.Children.Add(actionHeader);

            for (int i = 0; i < sc.Actions.Count; i++)
            {
                int idx = i;
                var act = sc.Actions[i];
                var card = new Border
                {
                    Background = KerfBrand.FigmaCardBrush,
                    BorderBrush = (i == _stepExecutionIndex) ? KerfBrand.MintBrush : KerfBrand.FigmaBorderBrush,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(6, 4, 6, 4),
                    Margin = new Thickness(0, 0, 0, 3)
                };
                var row = new DockPanel { LastChildFill = true };
                var btns = new StackPanel { Orientation = Orientation.Horizontal };
                btns.Children.Add(CreateMiniIconBtn("↑", () => { if (idx > 0) { var t = sc.Actions[idx]; sc.Actions.RemoveAt(idx); sc.Actions.Insert(idx - 1, t); MarkDirty(); RebuildScenarioBuilder(); } }));
                btns.Children.Add(CreateMiniIconBtn("↓", () => { if (idx < sc.Actions.Count - 1) { var t = sc.Actions[idx]; sc.Actions.RemoveAt(idx); sc.Actions.Insert(idx + 1, t); MarkDirty(); RebuildScenarioBuilder(); } }));
                btns.Children.Add(CreateMiniIconBtn("✕", () => { sc.Actions.RemoveAt(idx); MarkDirty(); RebuildScenarioList(); RebuildScenarioBuilder(); }));
                DockPanel.SetDock(btns, Dock.Right);
                row.Children.Add(btns);

                row.Children.Add(new TextBlock
                {
                    Text = string.Format("{0}. {1}", i + 1, act.ToDisplaySummary()),
                    FontSize = 11,
                    Foreground = KerfBrand.TextWhiteBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                });
                card.Child = row;
                _scenarioBuilderStack.Children.Add(card);
            }

            // Add Action Builder
            _scenarioBuilderStack.Children.Add(BuildAddActionCard(sc));

            // 3. Assertions list
            var asrTitle = CreateSectionHeader("ASSERTIONS (" + sc.Assertions.Count + ")");
            asrTitle.Margin = new Thickness(0, 10, 0, 4);
            _scenarioBuilderStack.Children.Add(asrTitle);

            for (int i = 0; i < sc.Assertions.Count; i++)
            {
                int idx = i;
                var asr = sc.Assertions[i];
                var card = new Border
                {
                    Background = KerfBrand.FigmaCardBrush,
                    BorderBrush = KerfBrand.FigmaBorderBrush,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(6, 4, 6, 4),
                    Margin = new Thickness(0, 0, 0, 3)
                };
                var row = new DockPanel { LastChildFill = true };
                var delBtn = CreateMiniIconBtn("✕", () => { sc.Assertions.RemoveAt(idx); MarkDirty(); RebuildScenarioList(); RebuildScenarioBuilder(); });
                DockPanel.SetDock(delBtn, Dock.Right);
                row.Children.Add(delBtn);

                row.Children.Add(new TextBlock
                {
                    Text = asr.ToDisplaySummary(),
                    FontSize = 11,
                    Foreground = KerfBrand.MintBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                });
                card.Child = row;
                _scenarioBuilderStack.Children.Add(card);
            }

            _scenarioBuilderStack.Children.Add(BuildAddAssertionCard(sc));

            // 4. Scenario Configuration
            if (sc.Configuration == null) sc.Configuration = new TestConfiguration();
            _scenarioBuilderStack.Children.Add(CreateSectionHeader("TEST CONFIGURATION"));
            var cfgCard = CreateInfoCard();
            var cfgStack = new StackPanel();

            var dimRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            dimRow.Children.Add(new TextBlock { Text = "Viewport", FontSize = 10.5, Foreground = KerfBrand.TextMutedBrush, VerticalAlignment = VerticalAlignment.Center, Width = 62 });
            var cfgW = KerfBrand.CreateDarkRoundedTextBox(((int)Math.Round(sc.Configuration.ViewportWidth)).ToString(CultureInfo.InvariantCulture), 58, 22, 4);
            cfgW.FontSize = 10.5;
            var cfgH = KerfBrand.CreateDarkRoundedTextBox(((int)Math.Round(sc.Configuration.ViewportHeight)).ToString(CultureInfo.InvariantCulture), 58, 22, 4);
            cfgH.FontSize = 10.5;
            cfgW.TextChanged += (s, e) => { double w; if (double.TryParse(cfgW.Text, NumberStyles.Any, CultureInfo.InvariantCulture, out w) && w > 0) { sc.Configuration.ViewportWidth = w; MarkDirty(); } };
            cfgH.TextChanged += (s, e) => { double h; if (double.TryParse(cfgH.Text, NumberStyles.Any, CultureInfo.InvariantCulture, out h) && h > 0) { sc.Configuration.ViewportHeight = h; MarkDirty(); } };
            dimRow.Children.Add(cfgW);
            dimRow.Children.Add(new TextBlock { Text = " × ", Foreground = KerfBrand.TextMutedBrush, VerticalAlignment = VerticalAlignment.Center });
            dimRow.Children.Add(cfgH);
            cfgStack.Children.Add(dimRow);

            var speedRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            speedRow.Children.Add(new TextBlock { Text = "Speed", FontSize = 10.5, Foreground = KerfBrand.TextMutedBrush, VerticalAlignment = VerticalAlignment.Center, Width = 62 });
            var cfgSpeed = KerfBrand.CreateDarkRoundedTextBox(sc.Configuration.PlaybackSpeed.ToString("0.##", CultureInfo.InvariantCulture), 58, 22, 4);
            cfgSpeed.FontSize = 10.5;
            cfgSpeed.TextChanged += (s, e) => { double sp; if (double.TryParse(cfgSpeed.Text, NumberStyles.Any, CultureInfo.InvariantCulture, out sp) && sp > 0) { sc.Configuration.PlaybackSpeed = sp; MarkDirty(); } };
            speedRow.Children.Add(cfgSpeed);
            var rmCheck = new CheckBox { Content = "Reduced Motion", IsChecked = sc.Configuration.ReducedMotion, Foreground = KerfBrand.TextWhiteBrush, FontSize = 10.5, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            rmCheck.Checked += (s, e) => { sc.Configuration.ReducedMotion = true; MarkDirty(); };
            rmCheck.Unchecked += (s, e) => { sc.Configuration.ReducedMotion = false; MarkDirty(); };
            speedRow.Children.Add(rmCheck);
            cfgStack.Children.Add(speedRow);

            var startRow = new StackPanel { Orientation = Orientation.Horizontal };
            startRow.Children.Add(new TextBlock { Text = "Start State", FontSize = 10.5, Foreground = KerfBrand.TextMutedBrush, VerticalAlignment = VerticalAlignment.Center, Width = 62 });
            var cfgStart = KerfBrand.CreateDarkRoundedTextBox(sc.Configuration.StartingStateName ?? string.Empty, 175, 22, 4);
            cfgStart.FontSize = 10.5;
            cfgStart.ToolTip = "Optional state name to override entry state";
            cfgStart.TextChanged += (s, e) => { sc.Configuration.StartingStateName = cfgStart.Text.Trim(); MarkDirty(); };
            startRow.Children.Add(cfgStart);
            cfgStack.Children.Add(startRow);

            cfgCard.Child = cfgStack;
            _scenarioBuilderStack.Children.Add(cfgCard);
        }

        private FrameworkElement BuildAddActionCard(BehaviourScenario sc)
        {
            var box = new Border
            {
                Background = KerfBrand.FigmaCanvasBrush,
                BorderBrush = KerfBrand.FigmaBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8),
                Margin = new Thickness(0, 4, 0, 0)
            };
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock { Text = "Add Action", FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = KerfBrand.TextMutedBrush, Margin = new Thickness(0, 0, 0, 4) });

            _addActionTypeCombo = KerfBrand.CreateDarkComboBox(250, 24);
            _addActionTypeCombo.FontSize = 11;
            foreach (ScenarioActionType t in Enum.GetValues(typeof(ScenarioActionType)))
            {
                _addActionTypeCombo.Items.Add(t);
            }
            _addActionTypeCombo.SelectedIndex = 0;
            stack.Children.Add(_addActionTypeCombo);

            _addActionParamsPanel = new StackPanel { Margin = new Thickness(0, 6, 0, 6) };
            stack.Children.Add(_addActionParamsPanel);

            Func<ScenarioAction> buildActionFromUi = null;
            Action rebuildParams = () =>
            {
                _addActionParamsPanel.Children.Clear();
                var selectedType = (ScenarioActionType)_addActionTypeCombo.SelectedItem;
                buildActionFromUi = CreateActionParamControls(selectedType, _addActionParamsPanel);
            };
            _addActionTypeCombo.SelectionChanged += (s, e) => rebuildParams();
            rebuildParams();

            var addBtn = KerfBrand.CreatePrimaryButton("+ Add Action", () =>
            {
                if (buildActionFromUi != null)
                {
                    sc.Actions.Add(buildActionFromUi());
                    MarkDirty();
                    RebuildScenarioList();
                    RebuildScenarioBuilder();
                }
            }, 5);
            addBtn.Height = 25;
            addBtn.Padding = new Thickness(10, 2, 10, 2);
            addBtn.FontSize = 11;
            stack.Children.Add(addBtn);

            box.Child = stack;
            return box;
        }

        private Func<ScenarioAction> CreateActionParamControls(ScenarioActionType type, StackPanel host)
        {
            var smDef = _session.Runtime.StateMachine != null ? _session.Runtime.StateMachine.Definition : null;

            if (type == ScenarioActionType.TriggerEvent ||
                type == ScenarioActionType.SetInput ||
                type == ScenarioActionType.ToggleBoolInput ||
                type == ScenarioActionType.ChangeNumberInput ||
                type == ScenarioActionType.ChangeStringInput)
            {
                var inputBox = KerfBrand.CreateDarkRoundedTextBox(string.Empty, double.NaN, 24, 4);
                inputBox.FontSize = 11;
                var names = GetAvailableInputNames(type);
                if (names.Count > 0) inputBox.Text = names[0];

                host.Children.Add(new TextBlock { Text = "Input / Trigger Name:", FontSize = 10, Foreground = KerfBrand.TextMutedBrush });
                host.Children.Add(inputBox);

                if (names.Count > 0)
                {
                    var quickCombo = KerfBrand.CreateDarkComboBox(250, 22);
                    quickCombo.FontSize = 10.5;
                    quickCombo.Margin = new Thickness(0, 3, 0, 3);
                    foreach (var n in names) quickCombo.Items.Add(n);
                    quickCombo.SelectedIndex = 0;
                    quickCombo.SelectionChanged += (s, e) => { if (quickCombo.SelectedItem != null) inputBox.Text = quickCombo.SelectedItem.ToString(); };
                    host.Children.Add(quickCombo);
                }

                TextBox valBox = null;
                if (type != ScenarioActionType.TriggerEvent && type != ScenarioActionType.ToggleBoolInput)
                {
                    host.Children.Add(new TextBlock { Text = "Value:", FontSize = 10, Foreground = KerfBrand.TextMutedBrush, Margin = new Thickness(0, 3, 0, 0) });
                    valBox = KerfBrand.CreateDarkRoundedTextBox(type == ScenarioActionType.ChangeNumberInput ? "0" : "true", double.NaN, 24, 4);
                    valBox.FontSize = 11;
                    host.Children.Add(valBox);
                }

                return () =>
                {
                    var act = new ScenarioAction(type);
                    act.SetParam("name", inputBox.Text.Trim());
                    if (valBox != null)
                    {
                        if (type == ScenarioActionType.ChangeNumberInput)
                        {
                            double num;
                            if (double.TryParse(valBox.Text, NumberStyles.Any, CultureInfo.InvariantCulture, out num))
                                act.SetParam("value", num);
                            else
                                act.SetParam("value", valBox.Text);
                        }
                        else
                        {
                            act.SetParam("value", valBox.Text);
                        }
                    }
                    return act;
                };
            }

            if (type == ScenarioActionType.WaitDuration)
            {
                host.Children.Add(new TextBlock { Text = "Duration (ms):", FontSize = 10, Foreground = KerfBrand.TextMutedBrush });
                var msBox = KerfBrand.CreateDarkRoundedTextBox("300", double.NaN, 24, 4);
                msBox.FontSize = 11;
                host.Children.Add(msBox);
                return () =>
                {
                    var act = new ScenarioAction(type);
                    double ms;
                    if (!double.TryParse(msBox.Text, NumberStyles.Any, CultureInfo.InvariantCulture, out ms)) ms = 250.0;
                    act.SetParam("durationMs", ms);
                    return act;
                };
            }

            if (type == ScenarioActionType.WaitUntilState)
            {
                host.Children.Add(new TextBlock { Text = "Target State Name:", FontSize = 10, Foreground = KerfBrand.TextMutedBrush });
                var stateBox = KerfBrand.CreateDarkRoundedTextBox(string.Empty, double.NaN, 24, 4);
                stateBox.FontSize = 11;
                var states = GetAvailableStateNames();
                if (states.Count > 0) stateBox.Text = states[0];
                host.Children.Add(stateBox);

                host.Children.Add(new TextBlock { Text = "Timeout (ms):", FontSize = 10, Foreground = KerfBrand.TextMutedBrush, Margin = new Thickness(0, 3, 0, 0) });
                var toBox = KerfBrand.CreateDarkRoundedTextBox("3000", double.NaN, 24, 4);
                toBox.FontSize = 11;
                host.Children.Add(toBox);

                return () =>
                {
                    var act = new ScenarioAction(type);
                    act.SetParam("stateName", stateBox.Text.Trim());
                    double to;
                    if (!double.TryParse(toBox.Text, NumberStyles.Any, CultureInfo.InvariantCulture, out to)) to = 3000.0;
                    act.SetParam("timeoutMs", to);
                    return act;
                };
            }

            if (type == ScenarioActionType.PointerEvent)
            {
                host.Children.Add(new TextBlock { Text = "Target Layer Name/ID:", FontSize = 10, Foreground = KerfBrand.TextMutedBrush });
                var layerBox = KerfBrand.CreateDarkRoundedTextBox("Canvas", double.NaN, 24, 4);
                layerBox.FontSize = 11;
                host.Children.Add(layerBox);

                host.Children.Add(new TextBlock { Text = "Event Kind:", FontSize = 10, Foreground = KerfBrand.TextMutedBrush, Margin = new Thickness(0, 3, 0, 0) });
                var kindCombo = KerfBrand.CreateDarkComboBox(250, 24);
                kindCombo.FontSize = 11;
                kindCombo.Items.Add("Click");
                kindCombo.Items.Add("PointerEnter");
                kindCombo.Items.Add("PointerExit");
                kindCombo.Items.Add("PointerDown");
                kindCombo.Items.Add("PointerUp");
                kindCombo.SelectedIndex = 0;
                host.Children.Add(kindCombo);

                return () =>
                {
                    var act = new ScenarioAction(type);
                    act.SetParam("targetLayer", layerBox.Text.Trim());
                    act.SetParam("eventKind", kindCombo.SelectedItem != null ? kindCombo.SelectedItem.ToString() : "Click");
                    return act;
                };
            }

            if (type == ScenarioActionType.KeyInput || type == ScenarioActionType.SemanticAction)
            {
                string lbl = type == ScenarioActionType.KeyInput ? "Key Name (e.g. Space, Enter):" : "Semantic Action Name:";
                host.Children.Add(new TextBlock { Text = lbl, FontSize = 10, Foreground = KerfBrand.TextMutedBrush });
                var txtBox = KerfBrand.CreateDarkRoundedTextBox(type == ScenarioActionType.KeyInput ? "Space" : "submit", double.NaN, 24, 4);
                txtBox.FontSize = 11;
                host.Children.Add(txtBox);
                return () =>
                {
                    var act = new ScenarioAction(type);
                    act.SetParam(type == ScenarioActionType.KeyInput ? "key" : "action", txtBox.Text.Trim());
                    return act;
                };
            }

            return () => new ScenarioAction(type);
        }

        private FrameworkElement BuildAddAssertionCard(BehaviourScenario sc)
        {
            var box = new Border
            {
                Background = KerfBrand.FigmaCanvasBrush,
                BorderBrush = KerfBrand.FigmaBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8),
                Margin = new Thickness(0, 4, 0, 0)
            };
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock { Text = "Add Assertion", FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = KerfBrand.TextMutedBrush, Margin = new Thickness(0, 0, 0, 4) });

            _addAssertTypeCombo = KerfBrand.CreateDarkComboBox(250, 24);
            _addAssertTypeCombo.FontSize = 11;
            foreach (ScenarioAssertionType t in Enum.GetValues(typeof(ScenarioAssertionType)))
            {
                _addAssertTypeCombo.Items.Add(t);
            }
            _addAssertTypeCombo.SelectedIndex = 0;
            stack.Children.Add(_addAssertTypeCombo);

            _addAssertParamsPanel = new StackPanel { Margin = new Thickness(0, 6, 0, 6) };
            stack.Children.Add(_addAssertParamsPanel);

            Func<ScenarioAssertion> buildAssertFromUi = null;
            Action rebuildParams = () =>
            {
                _addAssertParamsPanel.Children.Clear();
                var selectedType = (ScenarioAssertionType)_addAssertTypeCombo.SelectedItem;
                buildAssertFromUi = CreateAssertionParamControls(selectedType, _addAssertParamsPanel);
            };
            _addAssertTypeCombo.SelectionChanged += (s, e) => rebuildParams();
            rebuildParams();

            var addBtn = KerfBrand.CreateSecondaryButton("+ Add Assertion", () =>
            {
                if (buildAssertFromUi != null)
                {
                    sc.Assertions.Add(buildAssertFromUi());
                    MarkDirty();
                    RebuildScenarioList();
                    RebuildScenarioBuilder();
                }
            }, 5);
            addBtn.Height = 25;
            addBtn.Padding = new Thickness(10, 2, 10, 2);
            addBtn.FontSize = 11;
            stack.Children.Add(addBtn);

            box.Child = stack;
            return box;
        }

        private Func<ScenarioAssertion> CreateAssertionParamControls(ScenarioAssertionType type, StackPanel host)
        {
            if (type == ScenarioAssertionType.NoRuntimeError)
            {
                return () => new ScenarioAssertion(type, string.Empty, true, "Expect no runtime errors");
            }

            if (type == ScenarioAssertionType.ExpectedState)
            {
                host.Children.Add(new TextBlock { Text = "Expected State:", FontSize = 10, Foreground = KerfBrand.TextMutedBrush });
                var stateBox = KerfBrand.CreateDarkRoundedTextBox(string.Empty, double.NaN, 24, 4);
                stateBox.FontSize = 11;
                var states = GetAvailableStateNames();
                if (states.Count > 0) stateBox.Text = states[states.Count - 1];
                host.Children.Add(stateBox);
                return () => new ScenarioAssertion(type, string.Empty, stateBox.Text.Trim());
            }

            if (type == ScenarioAssertionType.ExpectedInputValue)
            {
                host.Children.Add(new TextBlock { Text = "Input Name:", FontSize = 10, Foreground = KerfBrand.TextMutedBrush });
                var nameBox = KerfBrand.CreateDarkRoundedTextBox(string.Empty, double.NaN, 24, 4);
                nameBox.FontSize = 11;
                host.Children.Add(nameBox);
                host.Children.Add(new TextBlock { Text = "Expected Value:", FontSize = 10, Foreground = KerfBrand.TextMutedBrush, Margin = new Thickness(0, 3, 0, 0) });
                var valBox = KerfBrand.CreateDarkRoundedTextBox("true", double.NaN, 24, 4);
                valBox.FontSize = 11;
                host.Children.Add(valBox);
                return () => new ScenarioAssertion(type, nameBox.Text.Trim(), valBox.Text.Trim());
            }

            if (type == ScenarioAssertionType.ExpectedEvent)
            {
                host.Children.Add(new TextBlock { Text = "Expected Event Name:", FontSize = 10, Foreground = KerfBrand.TextMutedBrush });
                var evBox = KerfBrand.CreateDarkRoundedTextBox(string.Empty, double.NaN, 24, 4);
                evBox.FontSize = 11;
                host.Children.Add(evBox);
                return () => new ScenarioAssertion(type, evBox.Text.Trim(), evBox.Text.Trim());
            }

            if (type == ScenarioAssertionType.ExpectedTransition)
            {
                host.Children.Add(new TextBlock { Text = "From State (optional):", FontSize = 10, Foreground = KerfBrand.TextMutedBrush });
                var fromBox = KerfBrand.CreateDarkRoundedTextBox(string.Empty, double.NaN, 24, 4);
                fromBox.FontSize = 11;
                host.Children.Add(fromBox);
                host.Children.Add(new TextBlock { Text = "To State:", FontSize = 10, Foreground = KerfBrand.TextMutedBrush, Margin = new Thickness(0, 3, 0, 0) });
                var toBox = KerfBrand.CreateDarkRoundedTextBox(string.Empty, double.NaN, 24, 4);
                toBox.FontSize = 11;
                host.Children.Add(toBox);
                return () => new ScenarioAssertion(type, fromBox.Text.Trim(), toBox.Text.Trim());
            }

            // AnimationCompleted
            host.Children.Add(new TextBlock { Text = "State / Clip Name (optional):", FontSize = 10, Foreground = KerfBrand.TextMutedBrush });
            var animBox = KerfBrand.CreateDarkRoundedTextBox(string.Empty, double.NaN, 24, 4);
            animBox.FontSize = 11;
            host.Children.Add(animBox);
            return () => new ScenarioAssertion(type, animBox.Text.Trim(), true);
        }

        private List<string> GetAvailableInputNames(ScenarioActionType type)
        {
            var list = new List<string>();
            var sm = _session.Runtime.StateMachine;
            if (sm == null || sm.Definition == null) return list;
            if (sm.Definition.Inputs != null)
            {
                for (int i = 0; i < sm.Definition.Inputs.Count; i++)
                {
                    var inp = sm.Definition.Inputs[i];
                    if (inp == null || inp.Kind == InputKind.Folder || string.IsNullOrEmpty(inp.Name)) continue;
                    if (type == ScenarioActionType.TriggerEvent && inp.Kind != InputKind.Trigger) continue;
                    if (type == ScenarioActionType.ToggleBoolInput && inp.Kind != InputKind.Bool) continue;
                    if (type == ScenarioActionType.ChangeNumberInput && inp.Kind != InputKind.Number) continue;
                    list.Add(inp.Name);
                }
            }
            if (sm.Definition.ViewModelProperties != null)
            {
                for (int i = 0; i < sm.Definition.ViewModelProperties.Count; i++)
                {
                    var prop = sm.Definition.ViewModelProperties[i];
                    if (prop == null || string.IsNullOrEmpty(prop.Name)) continue;
                    if (type == ScenarioActionType.ChangeStringInput && prop.Kind != ViewModelPropertyKind.Text) continue;
                    if (!list.Contains(prop.Name)) list.Add(prop.Name);
                }
            }
            return list;
        }

        private List<string> GetAvailableStateNames()
        {
            var list = new List<string>();
            var sm = _session.Runtime.StateMachine;
            if (sm == null || sm.Definition == null || sm.Definition.Layers == null) return list;
            for (int l = 0; l < sm.Definition.Layers.Count; l++)
            {
                var layer = sm.Definition.Layers[l];
                if (layer == null || layer.States == null) continue;
                for (int s = 0; s < layer.States.Count; s++)
                {
                    var st = layer.States[s];
                    if (st != null && !string.IsNullOrEmpty(st.Name) && !list.Contains(st.Name))
                        list.Add(st.Name);
                }
            }
            return list;
        }

        private void SetTimelineFilter(string filter)
        {
            _timelineFilter = filter;
            foreach (var kvp in _timelineFilterButtons)
            {
                bool active = string.Equals(kvp.Key, filter, StringComparison.OrdinalIgnoreCase);
                kvp.Value.Background = active ? KerfBrand.MintBrush : KerfBrand.FigmaCardBrush;
                var tb = kvp.Value.Child as TextBlock;
                if (tb != null) tb.Foreground = active ? KerfBrand.TextBlackBrush : KerfBrand.TextMutedBrush;
            }
            RebuildTimeline();
        }

        private bool MatchesTimelineFilter(ExecutionRecordEntry entry)
        {
            if (entry == null) return false;
            if (string.Equals(_timelineFilter, "All", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(_timelineFilter, "Transitions", StringComparison.OrdinalIgnoreCase))
                return entry.Kind == ExecutionEventKind.TransitionStarted || entry.Kind == ExecutionEventKind.TransitionCompleted || entry.Kind == ExecutionEventKind.StateEntered;
            if (string.Equals(_timelineFilter, "Inputs", StringComparison.OrdinalIgnoreCase))
                return entry.Kind == ExecutionEventKind.InputChanged || entry.Kind == ExecutionEventKind.EventTriggered;
            if (string.Equals(_timelineFilter, "Interactions", StringComparison.OrdinalIgnoreCase))
                return entry.Kind == ExecutionEventKind.PointerEvent || entry.Kind == ExecutionEventKind.KeyboardEvent || entry.Kind == ExecutionEventKind.ReportedEvent;
            if (string.Equals(_timelineFilter, "Animations", StringComparison.OrdinalIgnoreCase))
                return entry.Kind == ExecutionEventKind.AnimationStarted || entry.Kind == ExecutionEventKind.AnimationCompleted || entry.Kind == ExecutionEventKind.AnimationLooped;
            if (string.Equals(_timelineFilter, "Errors", StringComparison.OrdinalIgnoreCase))
                return entry.Kind == ExecutionEventKind.RuntimeError || entry.Kind == ExecutionEventKind.RuntimeWarning;
            return true;
        }

        private void RebuildTimeline()
        {
            if (_timelineStack == null) return;
            _timelineStack.Children.Clear();
            var entries = _session.Recorder.Entries;
            for (int i = 0; i < entries.Count; i++)
            {
                AppendTimelineRow(entries[i]);
            }
        }

        private void AppendTimelineRow(ExecutionRecordEntry entry)
        {
            if (_timelineStack == null || entry == null || !MatchesTimelineFilter(entry)) return;

            bool isCurrent = entry.SequenceIndex == _session.CurrentEntryIndex;
            Color kindColor = GetEventKindColor(entry.Kind);

            var row = new Border
            {
                Tag = entry.SequenceIndex,
                Background = isCurrent ? KerfBrand.FreezeBrush(new SolidColorBrush(Color.FromArgb(40, 112, 217, 182))) : KerfBrand.FigmaCardBrush,
                BorderBrush = isCurrent ? KerfBrand.MintBrush : KerfBrand.FigmaBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(0, 0, 0, 2),
                Cursor = Cursors.Hand
            };

            var dock = new DockPanel { LastChildFill = true };

            var seqTxt = new TextBlock
            {
                Text = string.Format(CultureInfo.InvariantCulture, "#{0}  {1:0.00}s", entry.SequenceIndex + 1, entry.TimestampSeconds),
                FontFamily = new FontFamily("Consolas, Courier New"),
                FontSize = 10,
                Foreground = KerfBrand.TextMutedBrush,
                Width = 86,
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(seqTxt, Dock.Left);
            dock.Children.Add(seqTxt);

            var kindPill = new Border
            {
                Background = KerfBrand.FreezeBrush(new SolidColorBrush(Color.FromArgb(36, kindColor.R, kindColor.G, kindColor.B))),
                BorderBrush = KerfBrand.FreezeBrush(new SolidColorBrush(kindColor)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(5, 1, 5, 1),
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            kindPill.Child = new TextBlock
            {
                Text = entry.Kind.ToString(),
                FontSize = 9.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = KerfBrand.FreezeBrush(new SolidColorBrush(kindColor))
            };
            DockPanel.SetDock(kindPill, Dock.Left);
            dock.Children.Add(kindPill);

            var stateTxt = new TextBlock
            {
                Text = string.IsNullOrEmpty(entry.ActiveState) ? "" : ("[" + entry.ActiveState + "]"),
                FontSize = 10,
                Foreground = KerfBrand.MintBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0)
            };
            DockPanel.SetDock(stateTxt, Dock.Right);
            dock.Children.Add(stateTxt);

            var detailTxt = new TextBlock
            {
                Text = string.Format("{0} · {1}", entry.Name, entry.Details),
                FontSize = 11,
                Foreground = entry.Kind == ExecutionEventKind.RuntimeError ? KerfBrand.FreezeBrush(new SolidColorBrush(Color.FromRgb(248, 113, 113))) : KerfBrand.TextWhiteBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            dock.Children.Add(detailTxt);

            row.Child = dock;
            int seqIdx = entry.SequenceIndex;
            row.MouseLeftButtonUp += (s, e) =>
            {
                StopLiveSimulation();
                _session.SeekToEntryIndex(seqIdx);
            };
            _timelineStack.Children.Add(row);
            if (_timelineScroll != null && !_session.Recorder.IsReplaying)
                _timelineScroll.ScrollToEnd();
        }

        private void HighlightActiveTimelineRow()
        {
            if (_timelineStack == null) return;
            foreach (var child in _timelineStack.Children)
            {
                var row = child as Border;
                if (row == null || !(row.Tag is int)) continue;
                int seq = (int)row.Tag;
                bool active = seq == _session.CurrentEntryIndex;
                row.Background = active ? KerfBrand.FreezeBrush(new SolidColorBrush(Color.FromArgb(40, 112, 217, 182))) : KerfBrand.FigmaCardBrush;
                row.BorderBrush = active ? KerfBrand.MintBrush : KerfBrand.FigmaBorderBrush;
            }
        }

        private void RebuildStateInspector()
        {
            if (_stateInspectorStack == null) return;
            _stateInspectorStack.Children.Clear();
            var snap = _session.Runtime.GetRuntimeSnapshot();

            // 1. Live State Summary
            _stateInspectorStack.Children.Add(CreateSectionHeader("LIVE SIMULATION STATE"));
            var summaryCard = CreateInfoCard();
            var sStack = new StackPanel();
            sStack.Children.Add(CreateKeyValueRow("State Machine", snap.StateMachineName));
            sStack.Children.Add(CreateKeyValueRow("Active State", string.IsNullOrEmpty(snap.ActiveState) ? "<none>" : snap.ActiveState, KerfBrand.MintBrush));
            sStack.Children.Add(CreateKeyValueRow("Active Transition", string.IsNullOrEmpty(snap.ActiveTransition) ? "None" : string.Format("{0} ({1:0}%)", snap.ActiveTransition, snap.TransitionProgress * 100.0)));
            sStack.Children.Add(CreateKeyValueRow("Playback", string.Format("{0} · {1:0.00}s · {2:0.0}x", snap.PlaybackStatus, snap.CurrentTime, snap.PlaybackSpeed)));
            sStack.Children.Add(CreateKeyValueRow("Viewport", string.Format("{0:0} × {1:0} · ReducedMotion={2}", snap.ViewportWidth, snap.ViewportHeight, snap.ReducedMotion ? "On" : "Off")));
            summaryCard.Child = sStack;
            _stateInspectorStack.Children.Add(summaryCard);

            // 2. Live Interactive Inputs
            _stateInspectorStack.Children.Add(CreateSectionHeader("INPUTS & TRIGGERS (" + snap.Inputs.Count + ")"));
            if (snap.Inputs.Count == 0)
            {
                _stateInspectorStack.Children.Add(new TextBlock { Text = "No exposed inputs or ViewModel properties.", FontSize = 11, Foreground = KerfBrand.TextMutedBrush, Margin = new Thickness(0, 0, 0, 8) });
            }
            else
            {
                foreach (var inp in snap.Inputs)
                {
                    var inputSnap = inp;
                    var rowCard = CreateInfoCard();
                    rowCard.Margin = new Thickness(0, 0, 0, 4);
                    var dock = new DockPanel { LastChildFill = true };

                    var typeTag = new TextBlock
                    {
                        Text = inputSnap.Kind + (inputSnap.IsViewModel ? " (VM)" : ""),
                        FontSize = 9.5,
                        Foreground = KerfBrand.TextMutedBrush,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 8, 0)
                    };
                    DockPanel.SetDock(typeTag, Dock.Left);
                    dock.Children.Add(typeTag);

                    if (string.Equals(inputSnap.Kind, "Bool", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(inputSnap.Kind, "Boolean", StringComparison.OrdinalIgnoreCase))
                    {
                        bool bVal = inputSnap.Value is bool && (bool)inputSnap.Value;
                        TextBlock btnTxt;
                        var toggle = CreatePillButton(bVal ? "True" : "False", bVal, () =>
                        {
                            _session.SetInput(inputSnap.Name, !bVal);
                        }, out btnTxt);
                        toggle.Padding = new Thickness(10, 2, 10, 2);
                        DockPanel.SetDock(toggle, Dock.Right);
                        dock.Children.Add(toggle);
                    }
                    else if (string.Equals(inputSnap.Kind, "Trigger", StringComparison.OrdinalIgnoreCase))
                    {
                        TextBlock fireTxt;
                        var fireBtn = CreatePillButton("⚡ Fire", true, () =>
                        {
                            _session.TriggerEvent(inputSnap.Name);
                            _session.Step(1.0 / 60.0);
                        }, out fireTxt);
                        fireBtn.Padding = new Thickness(10, 2, 10, 2);
                        DockPanel.SetDock(fireBtn, Dock.Right);
                        dock.Children.Add(fireBtn);
                    }
                    else
                    {
                        var valStr = Convert.ToString(inputSnap.Value, CultureInfo.InvariantCulture) ?? string.Empty;
                        var tb = KerfBrand.CreateDarkRoundedTextBox(valStr, 84, 22, 4);
                        tb.FontSize = 11;
                        tb.KeyDown += (s, e) =>
                        {
                            if (e.Key == Key.Enter)
                            {
                                _session.SetInput(inputSnap.Name, tb.Text);
                                e.Handled = true;
                            }
                        };
                        var setBtn = CreateMiniIconBtn("Set", () => _session.SetInput(inputSnap.Name, tb.Text));
                        var ctrlStack = new StackPanel { Orientation = Orientation.Horizontal };
                        ctrlStack.Children.Add(tb);
                        ctrlStack.Children.Add(setBtn);
                        DockPanel.SetDock(ctrlStack, Dock.Right);
                        dock.Children.Add(ctrlStack);
                    }

                    dock.Children.Add(new TextBlock
                    {
                        Text = inputSnap.Name,
                        FontSize = 11.5,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = KerfBrand.TextWhiteBrush,
                        VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });

                    rowCard.Child = dock;
                    _stateInspectorStack.Children.Add(rowCard);
                }
            }

            // 3. Transition & Event History
            var recentTransitions = _session.Recorder.Entries
                .Where(e => e != null && (e.Kind == ExecutionEventKind.TransitionStarted || e.Kind == ExecutionEventKind.TransitionCompleted))
                .Reverse().Take(8).ToList();
            _stateInspectorStack.Children.Add(CreateSectionHeader("RECENT TRANSITIONS (" + recentTransitions.Count + ")"));
            var transCard = CreateInfoCard();
            if (recentTransitions.Count == 0)
            {
                transCard.Child = new TextBlock { Text = "No transitions recorded yet.", FontSize = 11, Foreground = KerfBrand.TextMutedBrush };
            }
            else
            {
                var tStack = new StackPanel();
                foreach (var tr in recentTransitions)
                {
                    tStack.Children.Add(new TextBlock
                    {
                        Text = string.Format(CultureInfo.InvariantCulture, "[{0:0.00}s] {1} ({2})", tr.TimestampSeconds, tr.Name, tr.Kind == ExecutionEventKind.TransitionStarted ? "Start" : "Done"),
                        FontSize = 10.5,
                        Foreground = KerfBrand.TextWhiteBrush,
                        Margin = new Thickness(0, 0, 0, 2)
                    });
                }
                transCard.Child = tStack;
            }
            _stateInspectorStack.Children.Add(transCard);

            // 4. Runtime Errors
            _stateInspectorStack.Children.Add(CreateSectionHeader("RUNTIME DIAGNOSTICS (" + snap.RuntimeErrors.Count + ")"));
            var errCard = CreateInfoCard();
            if (snap.RuntimeErrors.Count == 0)
            {
                errCard.Child = new TextBlock { Text = "No runtime errors.", FontSize = 11, Foreground = KerfBrand.MintBrush };
            }
            else
            {
                errCard.BorderBrush = KerfBrand.FreezeBrush(new SolidColorBrush(Color.FromRgb(239, 68, 68)));
                var eStack = new StackPanel();
                foreach (var err in snap.RuntimeErrors)
                {
                    eStack.Children.Add(new TextBlock
                    {
                        Text = err,
                        FontSize = 10.5,
                        Foreground = KerfBrand.FreezeBrush(new SolidColorBrush(Color.FromRgb(252, 165, 165))),
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 0, 0, 3)
                    });
                }
                errCard.Child = eStack;
            }
            _stateInspectorStack.Children.Add(errCard);
        }

        private void RebuildTestResults()
        {
            if (_testResultsStack == null) return;
            _testResultsStack.Children.Clear();

            if (_lastReports.Count == 0)
            {
                _testResultsStack.Children.Add(new TextBlock
                {
                    Text = "Run a scenario, Run All, or Verify Exported to inspect automated test results.",
                    FontSize = 11,
                    Foreground = KerfBrand.TextMutedBrush,
                    TextWrapping = TextWrapping.Wrap
                });
                return;
            }

            int passed = _lastReports.Count(r => r != null && r.Passed);
            int failed = _lastReports.Count - passed;
            double totalMs = _lastReports.Sum(r => r != null ? r.DurationMs : 0.0);

            var summaryCard = CreateInfoCard();
            summaryCard.BorderBrush = failed == 0 ? KerfBrand.MintBrush : KerfBrand.FreezeBrush(new SolidColorBrush(Color.FromRgb(239, 68, 68)));
            summaryCard.Child = new TextBlock
            {
                Text = string.Format(CultureInfo.InvariantCulture, "{0} Passed · {1} Failed · {2:0.0} ms total", passed, failed, totalMs),
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                Foreground = failed == 0 ? KerfBrand.MintBrush : KerfBrand.FreezeBrush(new SolidColorBrush(Color.FromRgb(252, 165, 165)))
            };
            _testResultsStack.Children.Add(summaryCard);

            foreach (var r in _lastReports)
            {
                if (r == null) continue;
                var card = CreateInfoCard();
                card.BorderBrush = r.Passed ? KerfBrand.MintBrush : KerfBrand.FreezeBrush(new SolidColorBrush(Color.FromRgb(239, 68, 68)));
                var stack = new StackPanel();

                var hdr = new DockPanel { LastChildFill = true };
                var statusBadge = new Border
                {
                    Background = r.Passed ? KerfBrand.MintBrush : KerfBrand.FreezeBrush(new SolidColorBrush(Color.FromRgb(220, 38, 38))),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(6, 1, 6, 1),
                    Margin = new Thickness(6, 0, 0, 0)
                };
                statusBadge.Child = new TextBlock
                {
                    Text = r.Passed ? "PASS" : "FAIL",
                    FontSize = 9.5,
                    FontWeight = FontWeights.Bold,
                    Foreground = r.Passed ? KerfBrand.TextBlackBrush : KerfBrand.TextWhiteBrush
                };
                DockPanel.SetDock(statusBadge, Dock.Right);
                hdr.Children.Add(statusBadge);

                hdr.Children.Add(new TextBlock
                {
                    Text = string.Format("{0} [{1}]", r.ScenarioName, r.RuntimeSource),
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = KerfBrand.TextWhiteBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                stack.Children.Add(hdr);

                stack.Children.Add(new TextBlock
                {
                    Text = string.Format(CultureInfo.InvariantCulture,
                        "Steps: {0}/{1} · Assertions: {2} passed, {3} failed · {4:0.0} ms · State: {5}",
                        r.ExecutedSteps, r.TotalSteps, r.PassedAssertions, r.FailedAssertions, r.DurationMs, r.FinalState),
                    FontSize = 10,
                    Foreground = KerfBrand.TextMutedBrush,
                    Margin = new Thickness(0, 4, 0, 4),
                    TextWrapping = TextWrapping.Wrap
                });

                foreach (var ar in r.AssertionResults)
                {
                    if (ar == null) continue;
                    stack.Children.Add(new TextBlock
                    {
                        Text = string.Format("{0} {1} (Expected: {2}, Actual: {3})",
                            ar.Passed ? "✓" : "✕", ar.Description, ar.ExpectedDisplay, ar.ActualDisplay),
                        FontSize = 10.5,
                        Foreground = ar.Passed ? KerfBrand.MintBrush : KerfBrand.FreezeBrush(new SolidColorBrush(Color.FromRgb(252, 165, 165))),
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 1, 0, 1)
                    });
                }

                if (!string.IsNullOrEmpty(r.ErrorSummary))
                {
                    stack.Children.Add(new TextBlock
                    {
                        Text = r.ErrorSummary,
                        FontSize = 10,
                        Foreground = KerfBrand.AmberBrush,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 4, 0, 0)
                    });
                }

                card.Child = stack;
                _testResultsStack.Children.Add(card);
            }
        }

        private void RebuildCompatibilityPanel()
        {
            if (_compatibilityStack == null) return;
            _compatibilityStack.Children.Clear();

            TextBlock runMatrixTxt;
            var runBtn = CreatePillButton("▶ Run Compatibility Matrix", true, RunCompatibilityMatrix, out runMatrixTxt);
            runBtn.HorizontalAlignment = HorizontalAlignment.Left;
            runBtn.Margin = new Thickness(0, 0, 0, 8);
            _compatibilityStack.Children.Add(runBtn);

            if (_lastMatrixReport == null)
            {
                _compatibilityStack.Children.Add(new TextBlock
                {
                    Text = "Tests the selected scenario across Desktop/Tablet/Mobile viewports, 0.5x/2x speeds, Reduced Motion, repeated sequences, and unexpected events.",
                    FontSize = 11,
                    Foreground = KerfBrand.TextMutedBrush,
                    TextWrapping = TextWrapping.Wrap
                });
                return;
            }

            _compatibilityStack.Children.Add(CreateSectionHeader(string.Format("MATRIX: {0} ({1})",
                _lastMatrixReport.ScenarioName, _lastMatrixReport.AllPassed ? "ALL PASSED" : "ISSUES DETECTED")));

            foreach (var v in _lastMatrixReport.VariantReports)
            {
                if (v == null) continue;
                var card = CreateInfoCard();
                card.BorderBrush = v.Passed ? KerfBrand.MintBrush : KerfBrand.FreezeBrush(new SolidColorBrush(Color.FromRgb(239, 68, 68)));
                var stack = new StackPanel();
                var dock = new DockPanel { LastChildFill = true };
                var badge = new TextBlock
                {
                    Text = v.Passed ? "PASS" : "FAIL",
                    FontSize = 10,
                    FontWeight = FontWeights.Bold,
                    Foreground = v.Passed ? KerfBrand.MintBrush : KerfBrand.FreezeBrush(new SolidColorBrush(Color.FromRgb(248, 113, 113)))
                };
                DockPanel.SetDock(badge, Dock.Right);
                dock.Children.Add(badge);
                dock.Children.Add(new TextBlock
                {
                    Text = v.ConfigurationName,
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = KerfBrand.TextWhiteBrush
                });
                stack.Children.Add(dock);
                stack.Children.Add(new TextBlock
                {
                    Text = string.Format(CultureInfo.InvariantCulture, "State: {0} · Assertions: {1}/{2} · {3:0.0} ms",
                        v.FinalState, v.PassedAssertions, v.PassedAssertions + v.FailedAssertions, v.DurationMs),
                    FontSize = 10,
                    Foreground = KerfBrand.TextMutedBrush,
                    Margin = new Thickness(0, 2, 0, 0)
                });
                if (!string.IsNullOrEmpty(v.ErrorSummary))
                {
                    stack.Children.Add(new TextBlock
                    {
                        Text = v.ErrorSummary,
                        FontSize = 10,
                        Foreground = KerfBrand.AmberBrush,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 3, 0, 0)
                    });
                }
                card.Child = stack;
                _compatibilityStack.Children.Add(card);
            }
        }

        #endregion

        #region Small UI Helpers

        private void MarkDirty()
        {
            if (_markDocumentDirty != null) _markDocumentDirty();
        }

        private static Color GetEventKindColor(ExecutionEventKind kind)
        {
            switch (kind)
            {
                case ExecutionEventKind.TransitionStarted:
                case ExecutionEventKind.TransitionCompleted:
                case ExecutionEventKind.StateEntered:
                    return KerfBrand.Mint;
                case ExecutionEventKind.InputChanged:
                case ExecutionEventKind.EventTriggered:
                    return Color.FromRgb(96, 165, 250);
                case ExecutionEventKind.PointerEvent:
                case ExecutionEventKind.KeyboardEvent:
                case ExecutionEventKind.ReportedEvent:
                    return KerfBrand.Amber;
                case ExecutionEventKind.AnimationStarted:
                case ExecutionEventKind.AnimationCompleted:
                case ExecutionEventKind.AnimationLooped:
                    return Color.FromRgb(167, 139, 250);
                case ExecutionEventKind.RuntimeWarning:
                    return KerfBrand.Amber;
                case ExecutionEventKind.RuntimeError:
                    return Color.FromRgb(248, 113, 113);
                default:
                    return KerfBrand.TextMuted;
            }
        }

        private static TextBlock CreateSectionHeader(string title)
        {
            return new TextBlock
            {
                Text = title,
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Foreground = KerfBrand.TextMutedBrush,
                Margin = new Thickness(0, 6, 0, 4)
            };
        }

        private static Border CreateInfoCard()
        {
            return new Border
            {
                Background = KerfBrand.FigmaCardBrush,
                BorderBrush = KerfBrand.FigmaBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 6, 8, 6),
                Margin = new Thickness(0, 0, 0, 6)
            };
        }

        private static FrameworkElement CreateKeyValueRow(string key, string value, Brush valueBrush = null)
        {
            var dock = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 1, 0, 1) };
            var kTxt = new TextBlock
            {
                Text = key,
                FontSize = 10.5,
                Foreground = KerfBrand.TextMutedBrush,
                Width = 106
            };
            DockPanel.SetDock(kTxt, Dock.Left);
            dock.Children.Add(kTxt);
            dock.Children.Add(new TextBlock
            {
                Text = value ?? string.Empty,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = valueBrush != null ? valueBrush : KerfBrand.TextWhiteBrush,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            return dock;
        }

        private static Border CreatePillButton(string text, bool isPrimary, Action onClick, out TextBlock textBlock)
        {
            var border = new Border
            {
                Background = isPrimary ? KerfBrand.MintBrush : KerfBrand.FigmaCardBrush,
                BorderBrush = isPrimary ? KerfBrand.MintBrush : KerfBrand.FigmaBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(9, 4, 9, 4),
                Cursor = Cursors.Hand
            };
            textBlock = new TextBlock
            {
                Text = text,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = isPrimary ? KerfBrand.TextBlackBrush : KerfBrand.TextWhiteBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            border.Child = textBlock;
            border.MouseLeftButtonUp += (s, e) => { if (onClick != null) onClick(); };
            return border;
        }

        private static Border CreateToolbarButton(string text, Action onClick, string tooltip = null)
        {
            var border = new Border
            {
                Background = KerfBrand.FigmaCardBrush,
                BorderBrush = KerfBrand.FigmaBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(4, 0, 0, 0),
                Cursor = Cursors.Hand,
                ToolTip = tooltip
            };
            border.Child = new TextBlock
            {
                Text = text,
                FontSize = 11,
                Foreground = KerfBrand.TextWhiteBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            border.MouseEnter += (s, e) => border.BorderBrush = KerfBrand.MintBrush;
            border.MouseLeave += (s, e) => border.BorderBrush = KerfBrand.FigmaBorderBrush;
            border.MouseLeftButtonUp += (s, e) => { if (onClick != null) onClick(); };
            return border;
        }

        private static Border CreateMiniIconBtn(string text, Action onClick)
        {
            var border = new Border
            {
                Background = KerfBrand.FigmaCardBrush,
                BorderBrush = KerfBrand.FigmaBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 1, 5, 1),
                Margin = new Thickness(3, 0, 0, 0),
                Cursor = Cursors.Hand
            };
            border.Child = new TextBlock
            {
                Text = text,
                FontSize = 10,
                Foreground = KerfBrand.TextWhiteBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            border.MouseEnter += (s, e) => border.BorderBrush = KerfBrand.MintBrush;
            border.MouseLeave += (s, e) => border.BorderBrush = KerfBrand.FigmaBorderBrush;
            border.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                if (onClick != null) onClick();
            };
            return border;
        }

        #endregion
    }
}
