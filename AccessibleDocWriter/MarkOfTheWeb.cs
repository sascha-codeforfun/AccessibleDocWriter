using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace AccessibleDocWriter;

/// <summary>
/// Windows' own note on a file that came from outside: browsers, mail programs and unpackers write
/// it beside a downloaded file as a second stream named Zone.Identifier, with the zone it came
/// from. The app reads it and nothing more: it never sets, changes or removes it. A file with
/// zone 3 (internet) or 4 (restricted) is read strictly. A file without the note is not thereby
/// known to be safe (the note is lost on a USB stick and by some unpackers); it is only not known
/// to be from outside.
/// </summary>
internal static class MarkOfTheWeb
{
    public static bool IsOn(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        try
        {
            using var stream = new FileStream(Path.GetFullPath(path) + ":Zone.Identifier", FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buffer = new byte[4096];
            int read = stream.Read(buffer, 0, buffer.Length);
            foreach (string line in Encoding.UTF8.GetString(buffer, 0, read).Split('\n'))
            {
                string text = line.Trim().Trim('﻿');
                if (text.StartsWith("ZoneId=", StringComparison.OrdinalIgnoreCase)
                    && int.TryParse(text["ZoneId=".Length..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int zone))
                {
                    return zone >= 3;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or System.Security.SecurityException)
        {
            // No such stream (the usual case), a drive that has none, or no right to read it: not marked.
        }

        return false;
    }
}
