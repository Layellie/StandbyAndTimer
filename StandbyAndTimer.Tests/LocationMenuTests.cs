using System.IO;
using System.Windows.Controls;
using StandbyAndTimer.Core.Interfaces;
using StandbyAndTimer.Core.Models;
using StandbyAndTimer.Tests.Maintenance;
using StandbyAndTimer.Services.Maintenance;
using StandbyAndTimer.ViewModels;
using StandbyAndTimer.Views;

namespace StandbyAndTimer.Tests;

public sealed class LocationMenuTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("sat_menu_").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private sealed class Folders(params string[] roots) : ICleanupTarget
    {
        public string Id => "nvidia-shader";
        public bool BlockedWhileGameRuns => false;
        public IReadOnlyList<string> Roots => roots;
        public Task<CleanupScan> ScanAsync(CancellationToken ct) => Task.FromResult(CleanupScan.NotFound);
        public Task<CleanupResult> CleanAsync(CancellationToken ct) => throw new NotSupportedException();
    }

    // A menu text takes "_" as "the next letter is the shortcut key": NV_Cache read NVCache.
    [Theory]
    [InlineData(1, "Str_Maint_OpenFolder")]   // one folder: just "Open folder" (the fake gives back the key)
    [InlineData(2, "NV_Cache")]
    public void A_folder_name_keeps_its_underscore(int folders, string expected)
    {
        string[] roots = [.. new[] { "NV_Cache", "DX_Cache" }.Take(folders).Select(n => Directory.CreateDirectory(Path.Combine(_dir, n)).FullName)];
        string? shown = null;
        Exception? error = null;
        var sta = new Thread(() =>
        {
            try
            {
                var vm = new MaintenanceViewModel([new Folders(roots)], new InMemoryCleanupStatsStore(), NullProxy.Of<ISystemInfoService>(),
                                                  new FakeTools(), NullProxy.Of<IDownloadsService>(), new FakeLocalization());
                var menu = new ContextMenu();
                MaintenancePanelView.PopulateRowContextMenu(menu, vm.Rows[0], vm);
                var item = (MenuItem)menu.Items[0]!;
                if (folders > 1) item = (MenuItem)item.Items[0]!;
                shown = new AccessText { Text = (string)item.Header }.Text.Replace("__", "\0").Replace("_", "").Replace('\0', '_');
            }
            catch (Exception ex) { error = ex; }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();

        Assert.Null(error);
        Assert.EndsWith(expected, shown);
    }
}
