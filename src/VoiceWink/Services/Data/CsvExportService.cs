using System.Globalization;
using System.Text;
using Serilog;
using VoiceWink.Models.Entities;

namespace VoiceWink.Services.Data;

/// <summary>
/// Export transcription history to CSV.
/// </summary>
public sealed class CsvExportService
{
    private static ILogger Logger => Log.ForContext<CsvExportService>();

    public string ExportToCsv(IEnumerable<TranscriptionRecord> transcriptions)
    {
        var sb = new StringBuilder();
        // HIS-18: the stored clock is UTC (History shows local time), so the header says so; the value format stays for existing parsers.
        // HIS-11: the two microphone columns are appended last, so existing column positions hold.
        // HIS-25: the image columns follow them, for the same reason; tags as stored, empty = Auto.
        sb.AppendLine("Id,Timestamp (UTC),Duration(s),TranscriptionModel,EnhancementModel,Language,Text,EnhancedText,WasEnhanced,Microphone,MicrophoneId,"
            + "ImageAspect,ImageSize,ImageQuality,ImageThinking,ImageFormat,ImageAsked,ImageVersions,ReferenceImages");

        foreach (var t in transcriptions)
        {
            sb.AppendLine(string.Join(",",
                t.Id.ToString(CultureInfo.InvariantCulture),
                EscapeCsv(t.Timestamp.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)),
                // InvariantCulture: a comma-decimal culture (nl-BE, fr-BE) would otherwise render
                // "12,3" and split the numeric field across two CSV columns, shifting every column
                // after it. Applies to both the History export and the GDPR history.csv (shared code).
                t.DurationSeconds.ToString("F1", CultureInfo.InvariantCulture),
                EscapeCsv(t.ModelName),
                EscapeCsv(t.EnhancementModelName ?? ""),
                EscapeCsv(t.Language ?? ""),
                EscapeCsv(t.Text),
                EscapeCsv(t.EnhancedText ?? ""),
                t.WasEnhanced,
                EscapeCsv(t.CaptureDeviceName ?? ""),
                EscapeCsv(t.CaptureDeviceTag ?? ""),
                EscapeCsv(t.ImageAspect ?? ""),
                EscapeCsv(t.ImageSizeTier ?? ""),
                EscapeCsv(t.ImageQuality ?? ""),
                EscapeCsv(t.ImageThinking ?? ""),
                EscapeCsv(t.ImageFormat ?? ""),
                EscapeCsv(t.ImageAsked ?? ""),
                t.ImageVersionCount?.ToString(CultureInfo.InvariantCulture) ?? "",
                ReferenceCount(t.ReferenceImagePath)));
        }

        return sb.ToString();
    }

    public async Task ExportToFileAsync(IEnumerable<TranscriptionRecord> transcriptions, string filePath)
    {
        var csv = ExportToCsv(transcriptions);
        await File.WriteAllTextAsync(filePath, csv, Encoding.UTF8).ConfigureAwait(false);
        // SEC-4: user-chosen destination — see LogPathProjection.
        Logger.Information("Exported transcriptions: filePath={UserFilePath}", Helpers.LogPathProjection.FileNameOnly(filePath));
    }

    // HIS-25: a count, never the paths — the export leaves the reference files' names out.
    private static string ReferenceCount(string? encoded)
    {
        var count = Helpers.ReferencePathList.Decode(encoded).Count;
        return count == 0 ? "" : count.ToString(CultureInfo.InvariantCulture);
    }

    private static string EscapeCsv(string value)
    {
        // Neutralize formula injection for spreadsheet applications.
        // A leading =, +, -, or @ (possibly after whitespace) is interpreted as a formula
        // by Excel/Sheets. Prepending a single quote forces text interpretation.
        var trimmed = value.AsSpan().TrimStart();
        if (trimmed.Length > 0 && trimmed[0] is '=' or '+' or '-' or '@')
        {
            value = "'" + value;
        }

        if (value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
        {
            return $"\"{value.Replace("\"", "\"\"")}\"";
        }
        return value;
    }
}
