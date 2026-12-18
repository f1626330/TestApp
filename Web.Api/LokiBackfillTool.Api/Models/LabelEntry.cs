using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;

namespace PMI.LokiBackfillTool.Api.Models;

/// <summary>
/// 一行 label 配置（名称 + 值），名称/值均可编辑，值候选项随名称联动过滤。
/// </summary>
public sealed class LabelEntry : INotifyPropertyChanged
{
    private string _name = string.Empty;
    private string _value = string.Empty;

    public LabelEntry()
    {
        ValueOptions = new ObservableCollection<string>();
    }

    public LabelEntry(string name, string value) : this()
    {
        _name = name;
        _value = value;
        RefreshValueOptions();
    }

    /// <summary>名称候选项（供每行 ComboBox 复用）。</summary>
    public IReadOnlyList<string> NameOptions => LabelCatalog.Names;

    /// <summary>值候选项，随 <see cref="Name"/> 变化刷新。</summary>
    public ObservableCollection<string> ValueOptions { get; }

    public string Name
    {
        get => _name;
        set
        {
            string newValue = value ?? string.Empty;
            if (_name == newValue)
            {
                return;
            }

            _name = newValue;
            OnPropertyChanged();
            RefreshValueOptions();
        }
    }

    public string Value
    {
        get => _value;
        set
        {
            string newValue = value ?? string.Empty;
            if (_value == newValue)
            {
                return;
            }

            _value = newValue;
            OnPropertyChanged();
        }
    }

    private void RefreshValueOptions()
    {
        IReadOnlyList<string> source = LabelCatalog.GetValues(_name);
        ValueOptions.Clear();
        foreach (string item in source)
        {
            ValueOptions.Add(item);
        }

        // 当前值不在候选集内时保留用户手输内容，不做清空
        if (string.IsNullOrWhiteSpace(_value) && source.Count > 0)
        {
            _value = source[0];
            OnPropertyChanged(nameof(Value));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>label 名称候选与取值目录。</summary>
public static class LabelCatalog
{
    public static readonly IReadOnlyList<string> Names = new[]
    {
        "site",
        "equipment_id",
        "equipment_type",
        "application",
        "job",
        "environment",
        "service_name"
    };

    private static readonly Dictionary<string, string[]> Values = new(StringComparer.OrdinalIgnoreCase)
    {
        ["site"] = new[] { "PMI_SH", "PMI_SZ" },
        ["equipment_id"] = new[] { "BFI-200E-4", "SZ-RD-JC1805" },
        ["equipment_type"] = new[] { "BFI" },
        ["application"] = new[] { "bfi-application" },
        ["job"] = new[] { "bfi-server" },
        ["environment"] = new[] { "dev", "development" },
        ["service_name"] = new[] { "bfi-application", "bfi-server" }
    };

    public static IReadOnlyList<string> GetValues(string name)
    {
        if (!string.IsNullOrWhiteSpace(name)
            && Values.TryGetValue(name.Trim(), out string[]? items))
        {
            return items;
        }

        // 未知名称：汇总全部已知取值作为参考候选，仍允许手输
        return Values.Values.SelectMany(v => v).Distinct(StringComparer.Ordinal).ToArray();
    }

    /// <summary>默认预置的四行 label。</summary>
    public static IEnumerable<LabelEntry> CreateDefaults()
    {
        yield return new LabelEntry("site", "PMI_SH");
        yield return new LabelEntry("equipment_id", "BFI-200E-4");
        yield return new LabelEntry("equipment_type", "BFI");
        yield return new LabelEntry("application", "bfi-application");
    }
}
