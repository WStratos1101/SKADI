// © 2026 Wstratos & Nguyen Gia Bao. All rights reserved.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MacSkua.Skadi.Services;
using System;
using System.Collections.Generic;
using System.Linq;

namespace MacSkua.Skadi.Views;

public partial class UltraPrepConfirmDialog : Window
{
    private readonly string _batchKey;
    private readonly DispatcherTimer _countdownTimer;
    private int _remainingSeconds = SkadiUltraPrepCoordinator.DefaultPopupTimeoutSeconds;
    private bool _decided;

    public UltraPrepDecision Result { get; private set; }

    public UltraPrepConfirmDialog()
        : this(string.Empty, Array.Empty<UltraPrepAccountRequest>())
    {
    }

    public UltraPrepConfirmDialog(string batchKey, IReadOnlyList<UltraPrepAccountRequest> requests)
    {
        InitializeComponent();
        _batchKey = batchKey;
        Result = UltraPrepDecision.Skip(batchKey);

        string bossName = requests.Count > 0 ? requests[0].BossName : "Ultra Boss";
        TitleText.Text = $"SKADI Ultra Prep — {bossName}";
        SubtitleText.Text = $"{requests.Count} account(s) meet the Gold threshold (> 30,000,000). Gold only — Adventure Coins (AC) are never spent.";

        bool hasForge = requests.Any(r => r.ForgeProposals.Count > 0);
        bool hasPotions = requests.Any(r => r.PotionProposals.Count > 0);

        long totalForgeGold = requests.Sum(r => r.ForgeProposals.Sum(p => (long)p.EstimatedGoldCost));
        long totalPotionGold = requests.Sum(r => r.PotionProposals.Sum(p => (long)p.EstimatedGoldCost));

        ApproveForgeCheck.IsEnabled = hasForge;
        ApproveForgeCheck.IsChecked = hasForge;
        ApproveForgeCheck.Content = hasForge
            ? $"Auto Forge Enhance unlocked slots (est. ~{totalForgeGold:N0} Gold)"
            : "Auto Forge Enhance (no unlocked upgrades needed)";

        ApprovePotionsCheck.IsEnabled = hasPotions;
        ApprovePotionsCheck.IsChecked = hasPotions;
        ApprovePotionsCheck.Content = hasPotions
            ? $"Buy potions directly with Gold at /alchemyacademy Shop 2036 (est. ~{totalPotionGold:N0} Gold)"
            : "Buy potions with Gold (all accounts stocked)";

        PopulateAccountCards(requests);

        _countdownTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _countdownTimer.Tick += OnCountdownTick;
        _countdownTimer.Start();

        Closed += (_, _) => _countdownTimer.Stop();
    }

    private void PopulateAccountCards(IReadOnlyList<UltraPrepAccountRequest> requests)
    {
        AccountsPanel.Children.Clear();
        foreach (UltraPrepAccountRequest req in requests.OrderBy(r => r.Username, StringComparer.OrdinalIgnoreCase))
        {
            var cardBody = new StackPanel { Spacing = 5 };

            var header = new DockPanel { LastChildFill = false };
            var leftInfo = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            leftInfo.Children.Add(new TextBlock
            {
                Text = req.Username,
                FontWeight = FontWeight.Bold,
                FontSize = 13,
                Foreground = Brushes.White,
                VerticalAlignment = VerticalAlignment.Center
            });
            leftInfo.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.Parse("#191D29")),
                BorderBrush = new SolidColorBrush(Color.Parse("#2B3142")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(0),
                Padding = new Thickness(6, 1),
                Child = new TextBlock
                {
                    Text = req.Role,
                    FontSize = 10.5,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = new SolidColorBrush(Color.Parse("#93C5FD"))
                }
            });
            DockPanel.SetDock(leftInfo, Dock.Left);
            header.Children.Add(leftInfo);

            var goldText = new TextBlock
            {
                Text = $"Gold: {req.Gold:N0}",
                FontSize = 12,
                FontWeight = FontWeight.SemiBold,
                Foreground = new SolidColorBrush(Color.Parse("#FBBF24")),
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(goldText, Dock.Right);
            header.Children.Add(goldText);
            cardBody.Children.Add(header);

            if (req.ForgeProposals.Count > 0)
            {
                foreach (UltraForgeSlotProposal fp in req.ForgeProposals)
                {
                    string warn = fp.OverwritesExistingForge ? " [WARN: Overwrites existing Forge]" : string.Empty;
                    cardBody.Children.Add(new TextBlock
                    {
                        Text = $"• Forge {fp.Slot}: {fp.CurrentItemName} ({fp.CurrentEnhanceLabel} → {fp.TargetEnhanceName}){warn}",
                        FontSize = 12,
                        Foreground = fp.OverwritesExistingForge
                            ? new SolidColorBrush(Color.Parse("#FCD34D"))
                            : new SolidColorBrush(Color.Parse("#D1D5DB")),
                        TextWrapping = TextWrapping.Wrap
                    });
                }
            }

            if (req.PotionProposals.Count > 0)
            {
                string pots = string.Join(", ", req.PotionProposals.Select(p => $"{p.ItemName} ({p.CurrentQuantity}→{p.TargetQuantity})"));
                cardBody.Children.Add(new TextBlock
                {
                    Text = $"• Potion (Gold): {pots}",
                    FontSize = 12,
                    Foreground = new SolidColorBrush(Color.Parse("#A7F3D0")),
                    TextWrapping = TextWrapping.Wrap
                });
            }

            if (!string.IsNullOrWhiteSpace(req.WarningMessage))
            {
                cardBody.Children.Add(new TextBlock
                {
                    Text = $"⚠ {req.WarningMessage}",
                    FontSize = 11.5,
                    Foreground = new SolidColorBrush(Color.Parse("#FCA5A5")),
                    TextWrapping = TextWrapping.Wrap
                });
            }

            AccountsPanel.Children.Add(new Border
            {
                Background = Brushes.Transparent,
                BorderBrush = new SolidColorBrush(Color.Parse("#1E222C")),
                BorderThickness = new Thickness(0, 0, 0, 1),
                CornerRadius = new CornerRadius(0),
                Padding = new Thickness(18, 11),
                Child = cardBody
            });
        }
    }

    private void OnCountdownTick(object? sender, EventArgs e)
    {
        _remainingSeconds--;
        if (_remainingSeconds <= 0)
        {
            _countdownTimer.Stop();
            if (!_decided)
            {
                _decided = true;
                Result = UltraPrepDecision.Skip(_batchKey);
                Close(Result);
            }
            return;
        }

        CountdownText.Text = $"Auto-skipping in {_remainingSeconds}s (AFK safe)...";
    }

    private void OnApplyClick(object? sender, RoutedEventArgs e)
    {
        if (_decided)
            return;
        _decided = true;
        _countdownTimer.Stop();
        Result = new UltraPrepDecision(
            BatchKey: _batchKey,
            ApproveForge: ApproveForgeCheck.IsEnabled && ApproveForgeCheck.IsChecked == true,
            ApprovePotions: ApprovePotionsCheck.IsEnabled && ApprovePotionsCheck.IsChecked == true,
            RememberForSession: RememberSessionCheck.IsChecked == true,
            DecidedUtcMs: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        Close(Result);
    }

    private void OnSkipClick(object? sender, RoutedEventArgs e)
    {
        if (_decided)
            return;
        _decided = true;
        _countdownTimer.Stop();
        Result = new UltraPrepDecision(
            BatchKey: _batchKey,
            ApproveForge: false,
            ApprovePotions: false,
            RememberForSession: RememberSessionCheck.IsChecked == true,
            DecidedUtcMs: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        Close(Result);
    }
}
