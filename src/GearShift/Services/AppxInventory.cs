using System;
using System.Collections.Generic;
using System.Text.Json;

namespace GearShift.Services;

/// <summary>Comprueba paquetes instalados y preparados para nuevos usuarios.</summary>
public sealed class AppxInventory
{
    private readonly Lazy<InventorySnapshot?> _inventory;

    public AppxInventory() : this(LoadInventory) { }

    public AppxInventory(Func<InventorySnapshot?> loader)
        => _inventory = new Lazy<InventorySnapshot?>(loader, System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);

    public bool? IsPresent(string packageName)
    {
        var inventory = _inventory.Value;
        if (inventory is null) return null;
        if (inventory.Names.Contains(packageName)) return true;
        return inventory.IsComplete ? false : null;
    }

    public int? Count => _inventory.Value?.Names.Count;

    private static InventorySnapshot? LoadInventory()
    {
        const string script = """
            $current = @(Get-AppxPackage -ErrorAction Stop | Select-Object -ExpandProperty Name)
            $names = @($current)
            $complete = $true

            try {
                $names += @(Get-AppxPackage -AllUsers -ErrorAction Stop | Select-Object -ExpandProperty Name)
            } catch { $complete = $false }

            try {
                $names += @(Get-AppxProvisionedPackage -Online -ErrorAction Stop | Select-Object -ExpandProperty DisplayName)
            } catch { $complete = $false }

            [pscustomobject]@{ Names = @($names | Sort-Object -Unique); Complete = $complete } | ConvertTo-Json -Compress
            """;

        var result = ShellRunner.PowerShell(script);
        if (!result.ok || string.IsNullOrWhiteSpace(result.stdout)) return null;

        try
        {
            var data = JsonSerializer.Deserialize<InventoryData>(result.stdout);
            if (data?.Names is null) return null;

            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in data.Names)
                if (!string.IsNullOrWhiteSpace(name)) names.Add(name);

            return new InventorySnapshot(names, data.Complete);
        }
        catch { return null; }
    }

    public sealed record InventorySnapshot(HashSet<string> Names, bool IsComplete);

    private sealed class InventoryData
    {
        public string[]? Names { get; set; }
        public bool Complete { get; set; }
    }
}
