using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using GearShift.Models;
using GearShift.Services;
using GearShift.Tweaks;
using L = GearShift.Services.LocalizationService;
using ThemeMode = GearShift.Services.ThemeMode;

namespace GearShift.ViewModels;

public sealed partial class MainViewModel
{
    public string LogSearchText
    {
        get => _logSearchText;
        set
        {
            _logSearchText = value ?? "";
            OnPropertyChanged();
            RunOnUI(() => FilteredLogEntries.Refresh());
            OnPropertyChanged(nameof(FilteredLogText));
            OnPropertyChanged(nameof(LogSummary));
            OnPropertyChanged(nameof(IsLogFilterEmpty));
        }
    }
    public string LogLevelFilter
    {
        get => _logLevelFilter;
        set
        {
            _logLevelFilter = value ?? "Todos";
            OnPropertyChanged();
            RunOnUI(() => FilteredLogEntries.Refresh());
            OnPropertyChanged(nameof(FilteredLogText));
            OnPropertyChanged(nameof(LogSummary));
            OnPropertyChanged(nameof(IsLogFilterEmpty));
        }
    }
    public IReadOnlyList<string> LogLevelFilters { get; } = new[] { "Todos", "Información", "Avisos", "Errores" };
    public bool LogAutoScroll
    {
        get => _logAutoScroll;
        set { _logAutoScroll = value; OnPropertyChanged(); }
    }
    public ObservableCollection<LogEntry> LogEntries { get; } = new();
    public ICollectionView FilteredLogEntries { get; }
    public string FilteredLogText => string.Join(Environment.NewLine,
        FilteredLogEntries.Cast<LogEntry>().Select(entry => entry.ToText()));
    public string LogSummary
    {
        get
        {
            var visible = FilteredLogEntries.Cast<LogEntry>().Count();
            var start = _sessionStart.ToString("HH:mm");
            return visible == LogEntries.Count
                ? L.Tr("{0} eventos desde las {1}", LogEntries.Count, start)
                : L.Tr("{0} de {1} eventos desde las {2}", visible, LogEntries.Count, start);
        }
    }
    public bool IsLogEmpty => LogEntries.Count == 0;
    public bool IsLogFilterEmpty => LogEntries.Count > 0 && !FilteredLogEntries.Cast<LogEntry>().Any();

    private bool MatchesLogFilter(LogEntry entry)
    {
        var levelMatches = LogLevelFilter switch
        {
            "Información" => entry.Level == LogLevel.Info,
            "Avisos" => entry.Level == LogLevel.Warning,
            "Errores" => entry.Level == LogLevel.Error,
            _ => true
        };
        if (!levelMatches) return false;

        var query = LogSearchText.Trim();
        return query.Length == 0 || entry.Message.Contains(query, StringComparison.OrdinalIgnoreCase);
    }


    public void AppendLog(string message, LogLevel? level = null)
    {
        var entry = new LogEntry
        {
            Level = level ?? LogEntry.Classify(message),
            Message = L.Tr(message)
        };

        RunOnUI(() =>
        {
            LogEntries.Add(entry);
            // Límite de memoria: 800 entradas son suficientes para una sesión de trabajo.
            while (LogEntries.Count > 800) LogEntries.RemoveAt(0);
            OnPropertyChanged(nameof(LogSummary));
            OnPropertyChanged(nameof(IsLogEmpty));
            OnPropertyChanged(nameof(IsLogFilterEmpty));
        });
    }

    public void ClearLog()
    {
        LogEntries.Clear();
        OnPropertyChanged(nameof(LogSummary));
        OnPropertyChanged(nameof(IsLogEmpty));
        OnPropertyChanged(nameof(IsLogFilterEmpty));
        AppendLog("Registro de la sesión vaciado.");
    }


}
