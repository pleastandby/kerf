using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Kerf.Services;

namespace Kerf.UI
{
    /// <summary>
    /// Shared account menu backed by Kerf's official website desktop callback.
    /// </summary>
    public static class KerfAccountMenu
    {
        private static readonly List<WeakReference> AccountButtons = new List<WeakReference>();

        public static Button CreateButton()
        {
            var button = new Button
            {
                Height = 36,
                MinWidth = 112,
                MaxWidth = 210,
                Padding = new Thickness(11, 0, 10, 0),
                Background = KerfBrand.PanelSurfaceBrush,
                Foreground = KerfBrand.TextWhiteBrush,
                BorderBrush = KerfBrand.BorderSubtleBrush,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                FontFamily = KerfBrand.UiFontFamily,
                FontSize = 13,
                Template = KerfBrand.CreateRoundedButtonTemplate(8),
                ToolTip = "Kerf account, updates, and notifications"
            };

            var contents = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            contents.Children.Add(new TextBlock
            {
                Text = "\uE77B",
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 15,
                Foreground = KerfBrand.TextMutedBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            });
            var accountLabel = new TextBlock
            {
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 145
            };
            contents.Children.Add(accountLabel);
            contents.Children.Add(new TextBlock
            {
                Text = "\uE70D",
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 10,
                Foreground = KerfBrand.TextMutedBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0)
            });
            button.Content = contents;

            button.Click += (s, e) =>
            {
                ContextMenu menu = button.ContextMenu;
                menu.PlacementTarget = button;
                menu.Placement = PlacementMode.Bottom;
                menu.IsOpen = true;
            };
            button.MouseEnter += (s, e) =>
            {
                button.Background = KerfBrand.CardSurfaceBrush;
                button.BorderBrush = KerfBrand.BorderHoverBrush;
            };
            button.MouseLeave += (s, e) =>
            {
                button.Background = KerfBrand.PanelSurfaceBrush;
                button.BorderBrush = KerfBrand.BorderSubtleBrush;
            };

            AccountButtons.Add(new WeakReference(button));
            UpdateButton(button, accountLabel);
            return button;
        }

        private static ContextMenu CreateMenu(Button ownerButton)
        {
            var menu = new ContextMenu
            {
                MinWidth = 216,
                VerticalOffset = 4,
                HasDropShadow = true
            };
            KerfBrand.ApplyDarkContextMenuStyle(menu, 10);

            AccountSession session = TryLoadSession();
            bool hasValidSession = session != null && session.ExpiresAtUtc > DateTime.UtcNow;
            bool canRefresh = session != null && !string.IsNullOrWhiteSpace(session.RefreshToken);

            var heading = new MenuItem
            {
                Header = hasValidSession ? GetAccountName(session) : "Kerf account",
                IsEnabled = false,
                FontWeight = FontWeights.SemiBold,
                FontSize = 12,
                Padding = new Thickness(12, 7, 14, 7),
                Foreground = KerfBrand.TextMutedBrush
            };
            KerfBrand.ApplyDarkMenuItemStyle(heading);
            menu.Items.Add(heading);

            if (hasValidSession)
            {
                menu.Items.Add(CreateAction("Sign out", () => SignOut(ownerButton)));
            }
            else if (canRefresh)
            {
                menu.Items.Add(CreateAsyncAction("Reconnect account", () => RefreshStoredSessionAsync(ownerButton)));
                menu.Items.Add(CreateSignInAction("Sign in another account", ownerButton));
            }
            else
            {
                menu.Items.Add(CreateSignInAction("Sign in", ownerButton));
                menu.Items.Add(CreateSignInAction("Create account", ownerButton));
            }

            menu.Items.Add(KerfBrand.CreateDarkMenuSeparator());
            menu.Items.Add(CreateAction("Check for updates", () => ShowOnlineFeatureInfo(ownerButton, "Release updates")));
            menu.Items.Add(CreateAction("Notifications", () => ShowOnlineFeatureInfo(ownerButton, "Notifications")));

            string statusText = hasValidSession
                ? "Signed in to Kerf"
                : canRefresh ? "Session expired" : "Sign in for online services";
            menu.Items.Add(KerfBrand.CreateDarkMenuSeparator());
            var statusItem = new MenuItem
            {
                Header = statusText,
                IsEnabled = false,
                FontSize = 11.5,
                Padding = new Thickness(12, 6, 14, 6),
                Foreground = KerfBrand.TextMutedBrush
            };
            KerfBrand.ApplyDarkMenuItemStyle(statusItem);
            menu.Items.Add(statusItem);
            return menu;
        }

        private static MenuItem CreateSignInAction(string title, Button ownerButton)
        {
            return CreateAsyncAction(title, () => BeginWebsiteSignInAsync(ownerButton));
        }

        private static MenuItem CreateAction(string title, Action action)
        {
            var item = new MenuItem
            {
                Header = title,
                Padding = new Thickness(12, 8, 16, 8),
                Foreground = KerfBrand.TextWhiteBrush,
                FontSize = 13
            };
            KerfBrand.ApplyDarkMenuItemStyle(item);
            item.Click += (s, e) => action();
            return item;
        }

        private static MenuItem CreateAsyncAction(string title, Func<Task> action)
        {
            var item = new MenuItem
            {
                Header = title,
                Padding = new Thickness(12, 8, 16, 8),
                Foreground = KerfBrand.TextWhiteBrush,
                FontSize = 13
            };
            KerfBrand.ApplyDarkMenuItemStyle(item);
            item.Click += async (s, e) => await action();
            return item;
        }

        private static async Task BeginWebsiteSignInAsync(Button ownerButton)
        {
            Window owner = Window.GetWindow(ownerButton);
            var cancellation = new CancellationTokenSource();
            Window progress = CreateProgressWindow(owner, cancellation, "Finish signing in on Kerf's website. Kerf Studio will connect when the browser returns the account session.");
            progress.Show();
            try
            {
                var desktopAuth = new KerfDesktopAuthClient();
                AccountSession session = await desktopAuth.SignInWithWebsiteAsync(cancellation.Token);
                var accountClient = new KerfAccountClient();
                if (accountClient.IsConfigured)
                {
                    session.Account = await accountClient.GetCurrentAccountAsync(session.AccessToken, cancellation.Token);
                }
                KerfAccountSessionStore.Save(session);
                RefreshAccountButtons();
                progress.Close();

                string accountName = GetAccountName(session);
                string message = "Kerf Studio is signed in as " + accountName + ".";
                if (string.IsNullOrWhiteSpace(session.RefreshToken))
                    message += " The website callback did not include a refresh token, so sign in again when this one-hour session expires.";
                ShowInfoDialog(owner, "You're signed in", message);
            }
            catch (OperationCanceledException)
            {
                if (progress.IsVisible) progress.Close();
            }
            catch (Exception exception)
            {
                if (progress.IsVisible) progress.Close();
                ShowInfoDialog(owner, "Sign-in didn't finish", exception.Message);
            }
            finally
            {
                cancellation.Dispose();
            }
        }

        private static async Task RefreshStoredSessionAsync(Button ownerButton)
        {
            Window owner = Window.GetWindow(ownerButton);
            AccountSession current = TryLoadSession();
            if (current == null || string.IsNullOrWhiteSpace(current.RefreshToken)) return;

            var accountClient = new KerfAccountClient();
            if (!accountClient.IsConfigured)
            {
                await BeginWebsiteSignInAsync(ownerButton);
                return;
            }

            var cancellation = new CancellationTokenSource();
            Window progress = CreateProgressWindow(owner, cancellation, "Refreshing your Kerf account session.");
            progress.Show();
            try
            {
                current = await accountClient.RefreshSessionAsync(current.RefreshToken, current.Account, cancellation.Token);
                KerfAccountSessionStore.Save(current);
                RefreshAccountButtons();
                if (progress.IsVisible) progress.Close();
            }
            catch (OperationCanceledException)
            {
                if (progress.IsVisible) progress.Close();
            }
            catch (Exception exception)
            {
                if (progress.IsVisible) progress.Close();
                ShowInfoDialog(owner, "Couldn't reconnect", exception.Message);
            }
            finally
            {
                cancellation.Dispose();
            }
        }

        private static Window CreateProgressWindow(Window owner, CancellationTokenSource cancellation, string message)
        {
            var window = new Window
            {
                Title = "Kerf account",
                Width = 430,
                Height = 205,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
                Owner = owner,
                Background = KerfBrand.AppBackgroundBrush,
                Foreground = KerfBrand.TextWhiteBrush,
                FontFamily = KerfBrand.UiFontFamily,
                FontSize = 13,
                UseLayoutRounding = true
            };

            var root = new Grid { Margin = new Thickness(24) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var heading = new TextBlock
            {
                Text = "Connect your Kerf account",
                FontSize = 20,
                FontWeight = FontWeights.SemiBold,
                Foreground = KerfBrand.TextWhiteBrush,
                Margin = new Thickness(0, 0, 0, 12)
            };
            Grid.SetRow(heading, 0);
            root.Children.Add(heading);

            var description = new TextBlock
            {
                Text = message,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 20,
                Foreground = KerfBrand.TextMutedBrush,
                VerticalAlignment = VerticalAlignment.Top
            };
            Grid.SetRow(description, 1);
            root.Children.Add(description);

            var footer = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 14, 0, 0) };
            var note = new TextBlock
            {
                Text = "Your projects stay on this device.",
                FontSize = 12,
                Foreground = KerfBrand.TextMutedBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(note, Dock.Left);
            footer.Children.Add(note);
            var cancel = KerfBrand.CreateSecondaryButton("Cancel", () => cancellation.Cancel(), 8);
            cancel.MinWidth = 84;
            cancel.Padding = new Thickness(12, 7, 12, 7);
            DockPanel.SetDock(cancel, Dock.Right);
            footer.Children.Add(cancel);
            Grid.SetRow(footer, 2);
            root.Children.Add(footer);

            window.Content = root;
            window.Closed += (s, e) => cancellation.Cancel();
            return window;
        }

        private static void ShowOnlineFeatureInfo(Button ownerButton, string feature)
        {
            string description = feature + " will appear here when Kerf's website publishes the corresponding API endpoint.";
            AccountSession session = TryLoadSession();
            if (session == null || session.ExpiresAtUtc <= DateTime.UtcNow)
                description += " Sign in is available from this menu.";
            ShowInfoDialog(Window.GetWindow(ownerButton), feature, description);
        }

        private static void ShowInfoDialog(Window owner, string title, string message)
        {
            var dialog = new Window
            {
                Title = "Kerf account",
                Width = 430,
                Height = 238,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
                Owner = owner,
                Background = KerfBrand.AppBackgroundBrush,
                Foreground = KerfBrand.TextWhiteBrush,
                FontFamily = KerfBrand.UiFontFamily,
                FontSize = 13,
                UseLayoutRounding = true
            };

            var root = new Grid { Margin = new Thickness(24) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var heading = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            heading.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 20,
                FontWeight = FontWeights.SemiBold,
                Foreground = KerfBrand.TextWhiteBrush
            });
            heading.Children.Add(new TextBlock
            {
                Text = "Kerf online services",
                FontSize = 12,
                Foreground = KerfBrand.TextMutedBrush,
                Margin = new Thickness(0, 4, 0, 0)
            });
            Grid.SetRow(heading, 0);
            root.Children.Add(heading);

            var description = new TextBlock
            {
                Text = message,
                FontSize = 13,
                Foreground = KerfBrand.TextMutedBrush,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 20,
                VerticalAlignment = VerticalAlignment.Top
            };
            Grid.SetRow(description, 1);
            root.Children.Add(description);

            var footer = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 14, 0, 0) };
            var close = KerfBrand.CreatePrimaryButton("Done", () => dialog.Close(), 8);
            close.MinWidth = 80;
            close.Padding = new Thickness(16, 7, 16, 7);
            DockPanel.SetDock(close, Dock.Right);
            footer.Children.Add(close);
            Grid.SetRow(footer, 2);
            root.Children.Add(footer);

            dialog.Content = root;
            dialog.ShowDialog();
        }

        private static void SignOut(Button ownerButton)
        {
            try
            {
                new KerfAccountClient().SignOutAsync(null, CancellationToken.None).GetAwaiter().GetResult();
                RefreshAccountButtons();
            }
            catch (Exception exception)
            {
                ShowInfoDialog(Window.GetWindow(ownerButton), "Couldn't sign out", exception.Message);
            }
        }

        private static void RefreshAccountButtons()
        {
            for (int i = AccountButtons.Count - 1; i >= 0; i--)
            {
                var button = AccountButtons[i].Target as Button;
                if (button == null)
                {
                    AccountButtons.RemoveAt(i);
                    continue;
                }
                UpdateButton(button, GetAccountLabel(button));
            }
        }

        private static TextBlock GetAccountLabel(Button button)
        {
            var stack = button.Content as StackPanel;
            return stack != null && stack.Children.Count > 1 ? stack.Children[1] as TextBlock : null;
        }

        private static void UpdateButton(Button button, TextBlock label)
        {
            if (button == null || label == null) return;
            AccountSession session = TryLoadSession();
            bool active = session != null && session.ExpiresAtUtc > DateTime.UtcNow;
            label.Text = active ? GetAccountName(session) : "Sign in";
            button.ToolTip = active ? "Kerf account: " + GetAccountName(session) : "Sign in to Kerf for online services";
            button.ContextMenu = CreateMenu(button);
        }

        private static AccountSession TryLoadSession()
        {
            try { return KerfAccountSessionStore.Load(); }
            catch { return null; }
        }

        private static string GetAccountName(AccountSession session)
        {
            if (session == null || session.Account == null) return "Kerf account";
            if (!string.IsNullOrWhiteSpace(session.Account.DisplayName)) return session.Account.DisplayName;
            if (!string.IsNullOrWhiteSpace(session.Account.Email)) return session.Account.Email;
            return "Kerf account";
        }
    }
}
