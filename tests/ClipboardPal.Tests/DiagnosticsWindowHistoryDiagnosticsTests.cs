using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Platform;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed class DiagnosticsWindowHistoryDiagnosticsTests
{
    /// <summary>Shows localized history states and the session-relative save time in the real diagnostics window.</summary>
    [Fact]
    public async Task HistoryDiagnosticsFollowTheSessionReadingAndLanguage()
    {
        var session = HeadlessTestHost.For<FeedbackRenderTests.RenderApplication>();
        await session.Dispatch(() =>
        {
            using var diagnostics = new AppDiagnostics();
            using var stream = new MemoryStream();
            diagnostics.WriteReport(stream);
            using var report = JsonDocument.Parse(stream.ToArray());
            var history = report.RootElement.GetProperty("history");
            Assert.Equal("NotLoaded", history.GetProperty("status").GetString());
            Assert.Equal(JsonValueKind.Null, history.GetProperty("lastSuccessfulSaveSecondsAgo").ValueKind);

            var localization = new LocalizationService();
            var reading = new HistoryPersistenceDiagnostics(HistoryPersistenceStatus.LoadFailed, null);
            diagnostics.SetHistorySource(() => reading);
            var window = new DiagnosticsWindow(diagnostics, localization, null!);
            window.Show();
            try
            {
                var value = window.FindControl<TextBlock>("HistoryText")!;
                Assert.Contains(localization["diag.history.loadFailed"], value.Text);
                Assert.Contains(localization["diag.history.noSave"], value.Text);

                reading = new HistoryPersistenceDiagnostics(HistoryPersistenceStatus.CleanupPending, TimeSpan.FromSeconds(42));
                localization.SetLanguage(UiLanguage.Russian);
                Assert.Contains("Очистка изображений не завершена", value.Text);
                Assert.Contains("00:00:42", value.Text);
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }
}
