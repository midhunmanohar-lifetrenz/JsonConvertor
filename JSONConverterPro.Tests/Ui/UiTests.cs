using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using JSONConverterPro.Models;
using JSONConverterPro.Services;
using JSONConverterPro.ViewModels;
using JSONConverterPro.Views;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(JSONConverterPro.Tests.Ui.TestAppBuilder))]

namespace JSONConverterPro.Tests.Ui;

public class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp()
    {
        Environment.SetEnvironmentVariable("JCP_STATE_DIR", Path.Combine(Path.GetTempPath(), "jcp-ui-state-" + Guid.NewGuid().ToString("N")[..6]));
        return AppBuilder.Configure<JSONConverterPro.App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
    }
}

/// <summary>Stands in for the system file dialogs: records what was asked and answers with preset paths.</summary>
public sealed class FakeDialogs : IDialogService
{
    public string? Folder { get; set; }
    public Queue<string?> SavePaths { get; } = new();
    public List<string> SaveRequests { get; } = new();
    public bool ConfirmAnswer { get; set; } = true;
    public int FolderPrompts { get; private set; }
    public Task<IReadOnlyList<string>> PickFilesAsync() => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
    public Task<string?> PickFolderAsync(string? startFolder) { FolderPrompts++; return Task.FromResult(Folder); }
    public Task<string?> SaveFileAsync(string suggestedName, string extension, string typeLabel, string? startFolder)
    {
        SaveRequests.Add(suggestedName + "." + extension);
        return Task.FromResult(SavePaths.Count > 0 ? SavePaths.Dequeue() : null);
    }
    public string? Clipboard { get; private set; }
    public bool ClipboardAvailable { get; set; } = true;
    public Task<bool> SetClipboardTextAsync(string text) { if (ClipboardAvailable) Clipboard = text; return Task.FromResult(ClipboardAvailable); }
    public int ConfirmPrompts { get; private set; }
    public Task<bool> ConfirmAsync(string title, string message, string yes, string no) { ConfirmPrompts++; return Task.FromResult(ConfirmAnswer); }
}

public class UiTests
{
    private static string Samples
    {
        get
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !Directory.Exists(Path.Combine(d.FullName, "samples"))) d = d.Parent;
            return Path.Combine(d!.FullName, "samples");
        }
    }

    private static string ShotDir => Environment.GetEnvironmentVariable("JCP_SHOTS") ?? Path.Combine(Path.GetTempPath(), "jcp-shots");

    // Headless tests don't pump the dispatcher while awaiting, so spin it explicitly.
    private static void Pump(Task t, int timeoutMs = 60000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!t.IsCompleted && sw.ElapsedMilliseconds < timeoutMs) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
        Dispatcher.UIThread.RunJobs();
        Assert.True(t.IsCompleted, "task did not complete");
        t.GetAwaiter().GetResult();
    }

    private static void Spin(int ms)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
    }

    private static void Settle(MainViewModel vm)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        int stable = 0;
        while (sw.ElapsedMilliseconds < 30000)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(20);
            bool idle = !vm.PreviewBusy && vm.Files.All(f => f.Status != FileStatus.Analyzing);
            stable = idle ? stable + 1 : 0;
            if (stable > 8) break;
        }
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Types text into the paste area and waits for the live preview (the debounce is bypassed by refreshing directly).</summary>
    private static void SetPaste(MainViewModel vm, string text)
    {
        vm.PasteText = text;
        Pump(vm.RefreshPasteAsync());
        WaitForPaste(vm);
    }

    /// <summary>
    /// Waits until the debounced re-check (queued 450 ms after an edit) has started and finished, however long the
    /// machine takes, so it can't race the assertions. A fixed wait here failed now and then on a busy machine.
    /// </summary>
    private static void WaitForPaste(MainViewModel vm)
    {
        Spin(650);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (vm.PasteStatusKind == "busy" && sw.ElapsedMilliseconds < 30000) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        Dispatcher.UIThread.RunJobs();
    }

    private static void Shot(Window w, string name)
    {
        if (Environment.GetEnvironmentVariable("JCP_NOSHOT") == "1") return;
        Dispatcher.UIThread.RunJobs();
        Directory.CreateDirectory(ShotDir);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        w.CaptureRenderedFrame()?.Save(Path.Combine(ShotDir, name + ".png"));
    }

    // One window is shared by all UI tests (constructing a second window in the same headless session stalls);
    // every test still gets its own fresh object graph, view model and fake dialogs.
    private static MainWindow? _shared;

    private static (MainWindow win, MainViewModel vm, FakeDialogs dlg) Create(string? stateDir = null)
    {
        // Every view model gets its own settings file unless a test asks to share one.
        Environment.SetEnvironmentVariable("JCP_STATE_DIR", stateDir ?? Path.Combine(Path.GetTempPath(), "jcp-ui-state-" + Guid.NewGuid().ToString("N")[..6]));
        var dlg = new FakeDialogs();
        var sp = App.BuildServices(sc => sc.AddSingleton<IDialogService>(dlg));
        var vm = sp.GetRequiredService<MainViewModel>();
        if (_shared == null)
        {
            _shared = new MainWindow { Width = 1180, Height = 780 };
            _shared.Show();
        }
        _shared.DataContext = vm;
        Dispatcher.UIThread.RunJobs();
        return (_shared, vm, dlg);
    }

    private const string Hospital = """
    {"status":"success","message":"OK","data":[
      {"patientId":1001,"mrn":"000123","patientName":"John","demographics":{"age":35,"gender":"Male"},
       "visits":[{"visitId":"V001","visitType":"OP"},{"visitId":"V002","visitType":"IP"}]},
      {"patientId":1002,"mrn":"000124","patientName":"Zoë","demographics":{"age":29,"gender":"Female"},"visits":[{"visitId":"V003","visitType":"OP"}]}]}
    """;

    // ------------------------------------------------------------------ paste-first screen

    [AvaloniaFact]
    public void PasteScreen_LivePreview_Downloads_AndErrors()
    {
        var (win, vm, dlg) = Create();
        Assert.True(vm.IsConvertPage);                     // first screen is the paste area
        Shot(win, "10-convert-empty");
        Assert.False(vm.PasteHasPreview);
        Assert.Equal("idle", vm.PasteStatusKind);

        // Valid paste -> live preview on the same screen
        SetPaste(vm, Hospital);
        Assert.True(vm.PasteIsOk, vm.PasteStatusText);
        Assert.Contains("2 records", vm.PasteStatusText);
        Assert.Equal(2, vm.PastePreviewRows.Count);
        Assert.Equal("patientId", vm.PastePreviewColumns[0]);
        var grid = win.FindControl<DataGrid>("PastePreviewGrid")!;
        Assert.Equal(vm.PastePreviewColumns.Count, grid.Columns.Count);
        Shot(win, "11-convert-valid");

        // Download Excel: Save As dialog decides the location; nothing is written without it
        Pump(vm.DownloadExcelCommand.ExecuteAsync(null));
        Assert.Single(dlg.SaveRequests);                   // cancelled dialog (no queued path) -> nothing saved
        Assert.False(vm.ShowBanner);

        string dir = Path.Combine(Path.GetTempPath(), "jcp-ui-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(dir);
        string xlsx = Path.Combine(dir, "patients.xlsx");
        dlg.SavePaths.Enqueue(xlsx);
        Pump(vm.DownloadExcelCommand.ExecuteAsync(null));
        Assert.True(File.Exists(xlsx));
        Assert.Equal("success", vm.BannerKind);
        using (var wb = Harness.OpenXlsx(xlsx))
        {
            var ws = wb.Worksheet(1);
            Assert.Equal("patientId", ws.Cell(1, 1).GetString());
            Assert.Equal(1001.0, ws.Cell(2, 1).GetDouble());
            Assert.Equal("Zoë", Enumerable.Range(1, 12).Select(c => (c, h: ws.Cell(1, c).GetString())).Where(x => x.h == "patientName").Select(x => ws.Cell(3, x.c).GetString()).Single());
            Assert.Equal(3, ws.LastRowUsed()!.RowNumber());
        }
        Shot(win, "12-convert-saved");

        // Download CSV to a name without extension -> .csv is applied, same data
        string csvTarget = Path.Combine(dir, "patients");
        dlg.SavePaths.Enqueue(csvTarget + ".csv");
        Pump(vm.DownloadCsvCommand.ExecuteAsync(null));
        var rows = Harness.ReadCsv(Path.Combine(dir, "patients.csv"));
        Assert.Equal(3, rows.Count);
        Assert.Equal("patientId", rows[0][0]);
        Assert.Equal("1002", rows[2][0]);
        Assert.Contains("V001; V002", rows[1]);

        // Invalid JSON -> error shown, download blocked (no Save As prompt)
        SetPaste(vm, """[{"id":1},{"id":2,]""");
        Assert.True(vm.PasteIsError);
        Assert.Contains("not valid JSON", vm.PasteStatusText);
        Assert.False(vm.PasteHasPreview);
        Assert.Empty(vm.PastePreviewRows);
        int before = dlg.SaveRequests.Count;
        Pump(vm.DownloadCsvCommand.ExecuteAsync(null));
        Assert.Equal(before, dlg.SaveRequests.Count);
        Assert.Equal("warning", vm.BannerKind);
        Shot(win, "13-convert-error");

        // Several arrays -> must choose, then preview appears
        SetPaste(vm, """{"patients":[{"id":1}],"visits":[{"v":1},{"v":2}]}""");
        Assert.Equal("warn", vm.PasteStatusKind);
        Assert.True(vm.ShowPasteCandidates);
        Assert.False(vm.PasteHasPreview);
        vm.SelectedPasteCandidate = vm.PasteCandidates.First(c => c.Path == "visits");
        Spin(300); Pump(vm.RefreshPasteAsync()); WaitForPaste(vm);
        Assert.True(vm.PasteIsOk, vm.PasteStatusText);
        Assert.Equal(2, vm.PastePreviewRows.Count);
        Assert.Equal(new[] { "v" }, vm.PastePreviewColumns);

        // Empty text resets everything
        SetPaste(vm, "");
        Assert.Equal("idle", vm.PasteStatusKind);
        Assert.False(vm.PasteHasPreview);

        // Settings change updates the live preview
        SetPaste(vm, Hospital);
        vm.OrderIndex = 1;                                 // alphabetical
        WaitForPaste(vm);
        Assert.Equal("demographics.age", vm.PastePreviewColumns[0]);

        Directory.Delete(dir, true);
    }

    [AvaloniaFact]
    public void PasteScreen_ExistingFile_IsOverwrittenOnlyAfterSaveDialog()
    {
        var (win, vm, dlg) = Create();
        string dir = Path.Combine(Path.GetTempPath(), "jcp-ui-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(dir);
        string csv = Path.Combine(dir, "out.csv");
        File.WriteAllText(csv, "OLD");
        SetPaste(vm, """[{"a":1}]""");
        dlg.SavePaths.Enqueue(csv);                        // the OS dialog already confirmed overwriting this file
        Pump(vm.DownloadCsvCommand.ExecuteAsync(null));
        Assert.Contains("a", File.ReadAllText(csv));
        Assert.DoesNotContain("OLD", File.ReadAllText(csv));
        Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
        Directory.Delete(dir, true);
    }

    // ------------------------------------------------------------------ columns, search, presets, editor tools

    [AvaloniaFact]
    public void ColumnsView_Search_Presets_Format_ErrorJump_JsonLines()
    {
        var (win, vm, dlg) = Create();
        SetPaste(vm, Hospital);
        Assert.True(vm.ColumnRows.Count >= 7);
        Assert.Equal("number", vm.ColumnRows.First(c => c.Name == "patientId").Type);

        // Rules: mask, exclude, rename -> preview reflects them
        vm.ColumnRows.First(c => c.Name == "patientName").MaskIndex = 1;
        vm.ColumnRows.First(c => c.Name == "mrn").Include = false;
        vm.ColumnRows.First(c => c.Name == "demographics.age").RenameTo = "Age";
        WaitForPaste(vm);
        var cols = vm.PastePreviewColumns.ToList();
        Assert.DoesNotContain("mrn", cols);
        Assert.Contains("Age", cols);
        Assert.Equal("[REDACTED]", vm.PastePreviewRows[0][cols.IndexOf("patientName")]);
        Assert.Contains("1 excluded", vm.RulesSummary);
        Assert.Contains("1 masked", vm.RulesSummary);
        vm.PasteTab = "Columns";
        Shot(win, "14-columns");
        vm.PasteTab = "Preview";

        // Downloads use the same rules
        string dir = Path.Combine(Path.GetTempPath(), "jcp-ui-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(dir);
        dlg.SavePaths.Enqueue(Path.Combine(dir, "masked.csv"));
        Pump(vm.DownloadCsvCommand.ExecuteAsync(null));
        var rows = Harness.ReadCsv(Path.Combine(dir, "masked.csv"));
        Assert.DoesNotContain("mrn", rows[0]);
        Assert.Contains("Age", rows[0]);
        Assert.Equal("[REDACTED]", rows[1][rows[0].IndexOf("patientName")]);
        Assert.DoesNotContain("John", File.ReadAllText(Path.Combine(dir, "masked.csv")));

        // Search filters the preview rows
        vm.PasteSearch = "Zoë";
        Assert.Empty(vm.PastePreviewRows);                 // the name is redacted, so it can't be found
        vm.PasteSearch = "V003";
        Assert.Single(vm.PastePreviewRows);
        Assert.Contains("1 of 2", vm.PasteRowsText);
        vm.PasteSearch = "";
        Assert.Equal(2, vm.PastePreviewRows.Count);

        // Presets: save, reset, re-apply
        vm.PresetName = "Masked feed";
        vm.SavePresetCommand.Execute(null);
        Assert.Single(vm.Presets);
        vm.ResetRulesCommand.Execute(null);
        WaitForPaste(vm);
        Assert.Contains("mrn", vm.PastePreviewColumns);
        vm.SelectedPreset = vm.Presets[0];
        vm.ApplyPresetCommand.Execute(null);
        WaitForPaste(vm);
        Assert.DoesNotContain("mrn", vm.PastePreviewColumns);
        Assert.Contains("Age", vm.PastePreviewColumns);

        // More preview rows on request
        string many = "[" + string.Join(",", Enumerable.Range(1, 30).Select(i => $"{{\"id\":{i}}}")) + "]";
        vm.ResetRulesCommand.Execute(null);
        SetPaste(vm, many);
        Assert.Equal(10, vm.PastePreviewRows.Count);
        vm.PasteRowsIndex = 1;
        WaitForPaste(vm);
        Assert.Equal(30, vm.PastePreviewRows.Count);
        vm.PasteRowsIndex = 0;

        // Format pretty-prints and keeps Unicode readable
        vm.PasteText = "{\"a\":[1,2],\"b\":\"é\",\"c\":1.50}";
        vm.FormatPasteCommand.Execute(null);
        Assert.Contains("\n", vm.PasteText);
        Assert.Contains("é", vm.PasteText);
        Assert.Contains("1.50", vm.PasteText);             // numbers are written exactly as given

        // Syntax error: line is reported and the caret jumps there
        SetPaste(vm, "{\n  \"a\": 1,\n  \"b\": ]\n}");
        Assert.True(vm.HasErrorLocation);
        Assert.Equal(3, vm.PasteErrorLine);
        vm.GoToErrorCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        var box = win.FindControl<TextBox>("PasteBox")!;
        Assert.InRange(box.CaretIndex, 12, 20);            // somewhere on line 3
        Shot(win, "15-error");

        // JSON Lines pasted directly
        SetPaste(vm, "{\"a\":1}\n{\"a\":2}\n{\"a\":3}");
        Assert.True(vm.PasteIsOk, vm.PasteStatusText);
        Assert.Contains("3 records", vm.PasteStatusText);

        Directory.Delete(dir, true);
    }

    [AvaloniaFact]
    public void DarkTheme_AppliesAndIsRemembered()
    {
        string state = Path.Combine(Path.GetTempPath(), "jcp-ui-state-" + Guid.NewGuid().ToString("N")[..6]);
        var (win, vm, _) = Create(state);
        vm.ThemeIndex = 2;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Avalonia.Styling.ThemeVariant.Dark, Application.Current!.ActualThemeVariant);
        SetPaste(vm, Hospital);
        Shot(win, "20-dark-convert");
        vm.PasteTab = "Columns"; Shot(win, "21-dark-columns");
        vm.CurrentPage = "Settings"; Shot(win, "22-dark-settings");
        var (_, vm2, _) = Create(state);
        Assert.Equal(2, vm2.ThemeIndex);
        vm2.ThemeIndex = 1;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Avalonia.Styling.ThemeVariant.Light, Application.Current!.ActualThemeVariant);
    }

    // ------------------------------------------------------------------ privacy and persistence

    [AvaloniaFact]
    public void Shutdown_RemovesPastedDataFromDisk()
    {
        var (win, vm, dlg) = Create();
        SetPaste(vm, """{"patient":"Confidential","id":1}""");
        Assert.True(vm.PasteIsOk);
        Assert.True(Directory.Exists(MainViewModel.TempDir) && Directory.GetFiles(MainViewModel.TempDir).Length > 0);
        vm.Shutdown();
        Assert.False(Directory.Exists(MainViewModel.TempDir));
    }

    [AvaloniaFact]
    public void Settings_AreRememberedBetweenRuns()
    {
        string state = Path.Combine(Path.GetTempPath(), "jcp-ui-state-" + Guid.NewGuid().ToString("N")[..6]);
        var (_, vm1, _) = Create(state);
        vm1.IsExcel = false; vm1.SheetName = "Patients"; vm1.FlattenNested = false; vm1.ParseDates = false; vm1.ProtectCsv = false;
        vm1.ArrayModeIndex = 2; vm1.OrderIndex = 3; vm1.NullIndex = 1; vm1.DelimiterIndex = 2; vm1.CustomOrderText = "id\nname";

        var (_, vm2, _) = Create(state);                   // "next launch"
        Assert.False(vm2.IsExcel); Assert.Equal("Patients", vm2.SheetName); Assert.False(vm2.FlattenNested);
        Assert.False(vm2.ParseDates); Assert.False(vm2.ProtectCsv);
        Assert.Equal(2, vm2.ArrayModeIndex); Assert.Equal(3, vm2.OrderIndex); Assert.Equal(1, vm2.NullIndex);
        Assert.Equal(2, vm2.DelimiterIndex); Assert.Equal("id\nname", vm2.CustomOrderText);

        var (_, vm3, _) = Create();                        // a different profile starts with defaults
        Assert.True(vm3.IsExcel); Assert.True(vm3.ProtectCsv); Assert.Equal(0, vm3.ArrayModeIndex);
    }

    // ------------------------------------------------------------------ files (batch) pages

    [AvaloniaFact]
    public void Files_AddPreviewConvert_AsksForFolderEveryTime()
    {
        var (win, vm, dlg) = Create();
        string outDir = Path.Combine(Path.GetTempPath(), "jcp-ui-" + Guid.NewGuid().ToString("N")[..6]);
        dlg.Folder = outDir;
        vm.CurrentPage = "Files";

        Pump(vm.AddPathsAsync(new[]
        {
            Path.Combine(Samples, "02-his-patients-nested.json"), Path.Combine(Samples, "01-simple-array.json"),
            Path.Combine(Samples, "04-multiple-arrays-choose.json"), Path.Combine(Samples, "90-invalid.json"),
            Path.Combine(Samples, "91-empty.json"), Path.Combine(Samples, "notes.docx")
        }));
        Settle(vm);
        Shot(win, "02-files");

        var byName = vm.Files.ToDictionary(f => f.Name);
        Assert.Equal(FileStatus.Ready, byName["02-his-patients-nested.json"].Status);
        Assert.Equal(FileStatus.Ready, byName["01-simple-array.json"].Status);
        Assert.Equal(FileStatus.NeedsSelection, byName["04-multiple-arrays-choose.json"].Status);
        Assert.Equal(FileStatus.Invalid, byName["90-invalid.json"].Status);
        Assert.Contains("not valid JSON", byName["90-invalid.json"].Detail);
        Assert.Equal(FileStatus.Invalid, byName["91-empty.json"].Status);
        Assert.Equal(FileStatus.Invalid, byName["notes.docx"].Status);

        vm.CurrentPage = "Files";
        Settle(vm);
        Shot(win, "03-preview");
        Assert.True(vm.HasPreview);
        Assert.Equal(2, vm.PreviewRows.Count);
        Assert.Equal("patientId", vm.PreviewColumns[0]);

        vm.SelectFile(byName["01-simple-array.json"]);
        Assert.False(vm.HasPreview);                       // old records cleared immediately
        Settle(vm);
        Assert.Equal(3, vm.PreviewRows.Count);
        Assert.DoesNotContain("patientId", vm.PreviewColumns);

        vm.SelectFile(byName["04-multiple-arrays-choose.json"]);
        Settle(vm);
        Assert.True(vm.ShowCandidates);
        Assert.False(vm.HasPreview);
        vm.SelectedCandidate = vm.Candidates.First(c => c.Path == "appointments");
        Settle(vm);
        Assert.Equal(3, vm.PreviewRows.Count);

        foreach (var bad in vm.Files.Where(f => f.Status == FileStatus.Invalid).ToList()) vm.RemoveFile(bad);
        Assert.Equal(3, vm.Files.Count);

        // Folder is chosen by the user (not a default); cancelling the picker converts nothing
        dlg.Folder = null;
        Pump(vm.ConvertCommand.ExecuteAsync(null));
        Assert.Equal(1, dlg.FolderPrompts);
        Assert.All(vm.Files, f => Assert.NotEqual(FileStatus.Done, f.Status));
        Assert.False(Directory.Exists(outDir));

        dlg.Folder = outDir;
        int histBefore = vm.History.Count(h => h.Success);
        Pump(vm.ConvertCommand.ExecuteAsync(null));
        Assert.Equal(2, dlg.FolderPrompts);
        Assert.Equal("success", vm.BannerKind);
        Assert.All(vm.Files, f => Assert.Equal(FileStatus.Done, f.Status));
        Assert.Equal(new[] { "01-simple-array.xlsx", "02-his-patients-nested.xlsx", "04-multiple-arrays-choose.xlsx" },
            Directory.GetFiles(outDir, "*.xlsx").Select(Path.GetFileName).OrderBy(x => x).ToArray());
        Assert.Equal(3, vm.History.Count(h => h.Success) - histBefore);
        Shot(win, "06-converted");

        vm.ClearFilesCommand.Execute(null);
        Assert.Empty(vm.Files);
        Assert.False(vm.HasPreview);
        Directory.Delete(outDir, true);
    }

    [AvaloniaFact]
    public void Files_CsvBatch_UsesSettings()
    {
        var (win, vm, dlg) = Create();
        string outDir = Path.Combine(Path.GetTempPath(), "jcp-ui-" + Guid.NewGuid().ToString("N")[..6]);
        dlg.Folder = outDir;
        vm.IsExcel = false;
        vm.DelimiterIndex = 1;
        Pump(vm.AddPathsAsync(new[] { Path.Combine(Samples, "05-unicode-multilingual.json") }));
        Settle(vm);
        Pump(vm.ConvertCommand.ExecuteAsync(null));
        var csv = Path.Combine(outDir, "05-unicode-multilingual.csv");
        Assert.True(File.Exists(csv));
        Assert.Contains("नमस्ते;कोच्चि", File.ReadAllText(csv));
        vm.ClearFilesCommand.Execute(null);
        Directory.Delete(outDir, true);
    }

    // ------------------------------------------------------------------ 1.0.1 review fixes

    [AvaloniaFact]
    public void TempFolder_IsPrivateToThisProcess_AndStaleFoldersAreRemoved()
    {
        Assert.EndsWith("s-" + Environment.ProcessId, MainViewModel.TempDir);
        // A folder left by a copy that is no longer running, and a loose file from 1.0.0, are cleaned at startup.
        string stale = Path.Combine(MainViewModel.TempRoot, "s-999999990");
        Directory.CreateDirectory(stale);
        File.WriteAllText(Path.Combine(stale, "paste-1.json"), "{}");
        string loose = Path.Combine(MainViewModel.TempRoot, "paste-1.json");
        File.WriteAllText(loose, "{}");
        var (win, vm, dlg) = Create();
        Assert.False(Directory.Exists(stale));
        Assert.False(File.Exists(loose));
        vm.Shutdown();
    }

    [AvaloniaFact]
    public void Download_IsBlocked_UntilEditedTextHasBeenCheckedAgain()
    {
        var (win, vm, dlg) = Create();
        SetPaste(vm, """[{"id":1}]""");
        Assert.True(vm.PasteIsOk);
        vm.PasteText = """[{"id":2}]""";          // edited: the debounced check has not run yet
        Assert.False(vm.PasteIsOk);
        Pump(vm.DownloadCsvCommand.ExecuteAsync(null));
        Assert.Empty(dlg.SaveRequests);            // no Save dialog, nothing exported from the old text
        Pump(vm.RefreshPasteAsync()); WaitForPaste(vm);
        Assert.True(vm.PasteIsOk);
        vm.Shutdown();
    }

    [AvaloniaFact]
    public void VeryLargePaste_GoesToFilesPage_AndBatchAsksAboutReplacingOnce()
    {
        var (win, vm, dlg) = Create();
        string big = "[" + string.Join(",", Enumerable.Range(0, 260_000).Select(i => $"{{\"id\":{i},\"n\":\"row\"}}")) + "]";
        Assert.True(big.Length > MainViewModel.MaxEditorChars);
        vm.PasteText = big;
        Settle(vm); Spin(500); Settle(vm);
        Assert.Equal("", vm.PasteText);
        Assert.True(vm.IsFilesPage);
        Assert.Single(vm.Files);
        Assert.Equal(FileStatus.Ready, vm.Files[0].Status);
        Assert.StartsWith(MainViewModel.TempDir, vm.Files[0].Path);

        // Batch of two files whose outputs already exist: one question, answer reused.
        Pump(vm.AddPathsAsync(new[] { Path.Combine(Samples, "05-unicode-multilingual.json") }));
        Settle(vm);
        string outDir = Path.Combine(Path.GetTempPath(), "jcp-ui-" + Guid.NewGuid().ToString("N")[..6]);
        dlg.Folder = outDir; vm.IsExcel = false;
        Pump(vm.ConvertCommand.ExecuteAsync(null));
        Assert.Equal(0, dlg.ConfirmPrompts);
        Pump(vm.ConvertCommand.ExecuteAsync(null));
        Assert.Equal(1, dlg.ConfirmPrompts);
        Assert.All(vm.Files, f => Assert.Equal(FileStatus.Done, f.Status));
        vm.ClearFilesCommand.Execute(null);
        vm.Shutdown();
        Directory.Delete(outDir, true);
    }

    // ------------------------------------------------------------------ copy converted data

    [AvaloniaFact]
    public void CopyData_PutsHeaderAndEveryRecordOnTheClipboard_WithColumnRules()
    {
        var (win, vm, dlg) = Create();
        string many = "[" + string.Join(",", Enumerable.Range(1, 30).Select(i => $"{{\"id\":{i},\"name\":\"Name {i}\",\"note\":\"a,b\\tc\",\"secret\":\"s{i}\"}}")) + "]";
        SetPaste(vm, many);
        Assert.Equal(10, vm.PastePreviewRows.Count);                       // the preview shows only 10 records
        vm.ColumnRows.First(c => c.Name == "secret").MaskIndex = 1;        // redact
        vm.ColumnRows.First(c => c.Name == "note").Include = false;
        WaitForPaste(vm);

        Pump(vm.CopyDataCommand.ExecuteAsync(null));

        Assert.NotNull(dlg.Clipboard);
        var lines = dlg.Clipboard!.Split("\r\n");
        Assert.Equal(31, lines.Length);                                    // header + all 30 records, no trailing empty row
        var header = lines[0].Split('\t');
        Assert.Equal(new[] { "id", "name", "secret" }, header);            // header first, excluded column gone
        Assert.Equal(new[] { "30", "Name 30", "[REDACTED]" }, lines[30].Split('\t'));
        Assert.DoesNotContain(dlg.Clipboard, ch => ch == (char)0xFEFF);    // no byte-order mark
        Assert.Equal("Copied", vm.StatusText);
        Assert.Contains("30 rows", vm.BannerText);
        Assert.Empty(dlg.SaveRequests);                                    // copying never opens a Save dialog
        Assert.False(Directory.Exists(Path.Combine(MainViewModel.TempDir)) && Directory.GetDirectories(MainViewModel.TempDir).Any(d => Path.GetFileName(d).StartsWith("copy-")));
        vm.Shutdown();
    }

    [AvaloniaFact]
    public void CopyData_QuotesValuesThatContainTabsOrNewlines_AndRefusesWhenNothingIsValid()
    {
        var (win, vm, dlg) = Create();
        Pump(vm.CopyDataCommand.ExecuteAsync(null));                       // nothing pasted yet
        Assert.Null(dlg.Clipboard);
        Assert.Contains("Paste some valid JSON", vm.BannerText);

        SetPaste(vm, "[{\"a\":\"x\\ty\",\"b\":\"line1\\nline2\"}]");
        Pump(vm.CopyDataCommand.ExecuteAsync(null));
        Assert.Equal("a\tb\r\n\"x\ty\"\t\"line1\nline2\"", dlg.Clipboard);   // quoted, so they stay in one cell when pasted

        SetPaste(vm, "[{\"a\":");                                         // invalid JSON
        Assert.True(vm.PasteIsError);
        Pump(vm.CopyDataCommand.ExecuteAsync(null));
        Assert.Contains("Fix the JSON first", vm.BannerText);

        dlg.ClipboardAvailable = false;
        SetPaste(vm, "[{\"a\":1}]");
        Pump(vm.CopyDataCommand.ExecuteAsync(null));
        Assert.Contains("clipboard isn't available", vm.BannerText);
        vm.Shutdown();
    }
}
