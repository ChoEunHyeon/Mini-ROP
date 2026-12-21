using MiniROP.Engine;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;

namespace MiniROP.Visualization;

public partial class RnrAuditWindow : Window
{
    private readonly List<RnrAuditEntry> _allEntries = new();
    private readonly ObservableCollection<RnrAuditEntry> _filteredEntries = new();
    private long _lastMonotonicMs;

    public RnrAuditWindow()
    {
        InitializeComponent();
        AuditListBox.ItemsSource = _filteredEntries;

        // 창을 열기 전에 이미 찍혀 있던 기존 패킷들도 즉시 소급 분석
        foreach (var trace in SceneRuntime.Traces)
            AppendTrace(trace);

        SceneRuntime.TraceAdded += OnTraceAdded;
        SceneRuntime.TracesCleared += OnTracesCleared;

        Closed += (_, _) =>
        {
            SceneRuntime.TraceAdded -= OnTraceAdded;
            SceneRuntime.TracesCleared -= OnTracesCleared;
        };
    }

    private void OnTracesCleared()
    {
        _allEntries.Clear();
        _filteredEntries.Clear();
        _lastMonotonicMs = 0;
        RefreshScorecards();
    }

    private void OnTraceAdded(PacketTrace trace)
    {
        AppendTrace(trace);
    }

    private void AppendTrace(PacketTrace trace)
    {
        var entry = RnrAuditAnalyzer.Analyze(trace, _lastMonotonicMs);
        _lastMonotonicMs = trace.MonotonicMs;
        _allEntries.Add(entry);

        if (PassesFilter(entry))
        {
            _filteredEntries.Add(entry);
            AuditListBox.SelectedItem = entry;
            AuditListBox.ScrollIntoView(entry);
        }

        RefreshScorecards();
    }

    private bool PassesFilter(RnrAuditEntry e)
    {
        if (ChkIssuesOnly?.IsChecked == true && e.VerdictTag == "NORMAL")
            return false;

        int idx = DomainFilterCombo?.SelectedIndex ?? 0;
        RnrDomain target = idx switch
        {
            1 => RnrDomain.SlotA_UpperIt,
            2 => RnrDomain.Network_Infra,
            3 => RnrDomain.SlotB_RopCore,
            4 => RnrDomain.SlotC_Facility,
            5 => RnrDomain.SlotD_RobotVendor,
            _ => RnrDomain.All
        };

        return target == RnrDomain.All || e.OwnerDomain == target;
    }

    private void Filter_Changed(object sender, RoutedEventArgs e)
    {
        if (_filteredEntries == null) return;
        _filteredEntries.Clear();
        foreach (var item in _allEntries.Where(PassesFilter))
            _filteredEntries.Add(item);
    }

    private void RefreshScorecards()
    {
        int slotAIssues = _allEntries.Count(x => x.OwnerDomain == RnrDomain.SlotA_UpperIt && x.VerdictTag != "NORMAL");
        int infraIssues = _allEntries.Count(x => x.OwnerDomain == RnrDomain.Network_Infra && x.VerdictTag != "NORMAL");
        int ropFaults = _allEntries.Count(x => x.OwnerDomain == RnrDomain.SlotB_RopCore && x.VerdictTag == "FAULT");
        int ropDefended = _allEntries.Count(x => x.VerdictTag == "ROP_DEFENDED");
        int slotCIssues = _allEntries.Count(x => x.OwnerDomain == RnrDomain.SlotC_Facility && x.VerdictTag != "NORMAL");
        int slotDIssues = _allEntries.Count(x => x.OwnerDomain == RnrDomain.SlotD_RobotVendor && x.VerdictTag != "NORMAL");

        TxtCardSlotA.Text = $"유발 이벤트 {slotAIssues}건";
        TxtCardInfra.Text = $"망 지연/유실 {infraIssues}건";
        TxtCardSlotB.Text = $"과실 {ropFaults} / 방어 {ropDefended}건";
        TxtCardSlotC.Text = $"설비 이슈 {slotCIssues}건";
        TxtCardSlotD.Text = $"로봇 이슈 {slotDIssues}건";

        
    }

    private void BtnCopyReport_Click(object sender, RoutedEventArgs e)
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== MiniROP Multi-Vendor R&R / SLA Accountability Report ===");
        sb.AppendLine($"Generated At: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine("------------------------------------------------------------");

        foreach (var item in _filteredEntries)
        {
            sb.AppendLine($"[#{item.Seq} | +{item.MonotonicMs}ms (Δ{item.DeltaMs}ms)] [{item.VerdictTag}] {item.OwnerLabel} | {item.BoundaryHop}");
            sb.AppendLine($"  - Event : {item.IncidentSummary}");
            sb.AppendLine($"  - R&R   : {item.SlaActionGuide}");
        }

        Clipboard.SetText(sb.ToString());
        MessageBox.Show("현재 필터링된 R&R 감사 리포트가 클립보드에 복사되었습니다.", "R&R Audit Export",
            MessageBoxButton.OK, MessageBoxImage.Information);
    }
}