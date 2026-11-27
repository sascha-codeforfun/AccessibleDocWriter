using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AccessibleDocWriter.Core.Checks;
using AccessibleDocWriter.Core.Docx;
using AccessibleDocWriter.Core.Export;
using AccessibleDocWriter.Core.Fonts;
using AccessibleDocWriter.Core.Images;
using AccessibleDocWriter.Dialogs;
using HueThemeKit;
using Microsoft.Win32;

namespace AccessibleDocWriter;

/// <summary>New, open, save, export: the files the window reads and writes.</summary>
public partial class MainWindow
{
    /// <summary>Asks about unsaved changes. False means: stay with this document.</summary>
    private bool ConfirmDiscard()
    {
        Recheck(); // the answer has to be about the page as it is now, not as it was a moment ago
        if (!_dirty)
        {
            return true;
        }

        return HueMessage.Choose(this, "Save the changes?", "The document has changes that are not saved.", "Save", "Don't save") switch
        {
            HueChoice.Yes => Save(saveAs: false),
            HueChoice.No => true,
            _ => false,
        };
    }

    private void OnNewClick(object sender, RoutedEventArgs e)
    {
        if (ConfirmDiscard())
        {
            ShowDocument(NewDocument(), null);
            ImportHeading.Visibility = ImportText.Visibility = Visibility.Collapsed;
        }
    }

    private void OnOpenClick(object sender, RoutedEventArgs e)
    {
        if (!ConfirmDiscard())
        {
            return;
        }

        var dialog = new OpenFileDialog { Title = "Open a Word document", Filter = "Word documents (*.docx)|*.docx|All files (*.*)|*.*", CheckFileExists = true };
        if (StartFolder() is { } folder)
        {
            dialog.InitialDirectory = folder;
        }

        if (dialog.ShowDialog(this) == true)
        {
            OpenFile(dialog.FileName);
        }
    }

    private string? StartFolder() => _lastFolder is not null && Directory.Exists(_lastFolder) ? _lastFolder : null;

    /// <summary>
    /// Opens a .docx. The app's own file comes back as it was saved. A file from elsewhere is
    /// salvaged: its account is shown first, and the result has no file name, so saving can never
    /// overwrite the original.
    /// </summary>
    private void OpenFile(string path)
    {
        // A file Windows marks as downloaded is read strictly: only PNG, JPEG and GIF pictures are taken
        // from it whatever the settings say, and a picture with its SVG beside it is drawn anew.
        bool marked = MarkOfTheWeb.IsOn(path);
        bool otherFormats = !marked && App.Settings.OtherPictureFormats;
        ImportResult result;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            result = DocxReader.Read(path, App.Settings.NewSheet(), data => ToPng(data, otherFormats), strict: marked);
        }
        catch (DocxImportException ex)
        {
            Mouse.OverrideCursor = null;
            HueMessage.Show(this, "The file was not opened", ex.Message);
            return;
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }

        _lastFolder = Path.GetDirectoryName(Path.GetFullPath(path));
        string name = Path.GetFileName(path);
        if (result.Report.OwnFile && result.Report.IsLossless)
        {
            ShowDocument(result.Document, Path.GetFullPath(path));
            ImportHeading.Visibility = ImportText.Visibility = Visibility.Collapsed;
            if (marked)
            {
                // No account is shown for a file of the app's own, so the stricter reading is said here.
                Notice("Windows marks " + name + " as downloaded, so it was read with stricter checks, which takes a little longer. Once saved here it is a file of this computer.");
            }

            return;
        }

        var accepted = Ask.Import(this, name, result.Report);
        if (accepted is null)
        {
            return;
        }

        foreach (var suggestion in accepted)
        {
            suggestion.Apply(result.Document);
        }

        if (string.IsNullOrWhiteSpace(result.Document.Language))
        {
            result.Document.Language = App.Settings.Language;
        }

        ShowDocument(result.Document, null);
        _savedSignature = null; // no file of its own yet: unsaved until it is saved under a name
        Recheck();
        ImportText.Text = Ask.Describe(name, result.Report);
        ImportHeading.Visibility = ImportText.Visibility = Visibility.Visible;
        Notice("Taken over from " + name + ". The original is unchanged; save this document under a name of its own.");
    }

    private void OnSaveClick(object sender, RoutedEventArgs e) => Save(saveAs: false);

    private void OnSaveAsClick(object sender, RoutedEventArgs e) => Save(saveAs: true);

    /// <summary>Saves the document as .docx. False when it was not saved.</summary>
    private bool Save(bool saveAs)
    {
        Recheck();
        string? path = _path;
        if (saveAs || path is null)
        {
            var dialog = new SaveFileDialog
            {
                Title = "Save the document",
                Filter = "Word document (*.docx)|*.docx",
                DefaultExt = ".docx",
                AddExtension = true,
                FileName = SuggestedName() + ".docx",
            };
            if (StartFolder() is { } folder)
            {
                dialog.InitialDirectory = folder;
            }

            if (dialog.ShowDialog(this) != true)
            {
                return false;
            }

            path = dialog.FileName;
        }

        try
        {
            DocxWriter.Save(_doc, path, DateTimeOffset.Now);
        }
        catch (IOException ex)
        {
            HueMessage.Show(this, "The document was not saved", ex.Message);
            return false;
        }

        _path = Path.GetFullPath(path);
        _lastFolder = Path.GetDirectoryName(_path);
        _savedSignature = AccessibleDocWriter.Core.Model.DocumentSignature.Of(_doc);
        _dirty = false;
        Notice("Saved " + Path.GetFileName(_path) + ".");
        return true;
    }

    /// <summary>A file name from the document's file, else from its title, else a plain word.</summary>
    private string SuggestedName()
    {
        if (_path is not null)
        {
            return Path.GetFileNameWithoutExtension(_path);
        }

        string title = new string(_doc.Title.Trim().Select(c => Path.GetInvalidFileNameChars().Contains(c) ? ' ' : c).ToArray()).Trim();
        return title.Length == 0 ? "Document" : title.Length > 80 ? title[..80].Trim() : title;
    }

    /// <summary>
    /// Writes the PDF. A document with something left to fix is not exported: the file would
    /// carry the PDF/UA and PDF/A marks without meeting them.
    /// </summary>
    private void OnExportClick(object sender, RoutedEventArgs e)
    {
        Recheck();
        var fonts = FontLibrary.System;
        _issues = DocumentChecks.Run(_doc, fonts);
        ShowIssues();
        int open = _issues.Count(i => i.Level == IssueLevel.Fix);
        if (open > 0)
        {
            SideTabs.SelectedItem = CheckTab;
            HueMessage.Show(this, "Not ready to export",
                (open == 1 ? "One thing has" : open + " things have") + " to be fixed first. They are listed under Check; a click on one goes to its place.");
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Export as PDF",
            Filter = "PDF document (*.pdf)|*.pdf",
            DefaultExt = ".pdf",
            AddExtension = true,
            FileName = SuggestedName() + ".pdf",
        };
        if (StartFolder() is { } folder)
        {
            dialog.InitialDirectory = folder;
        }

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            var report = PdfExport.Save(_doc, dialog.FileName, fonts, AccessibleDocWriter.Core.Docx.Ooxml.AppName + " " + HueVersion.Number, DateTimeOffset.Now);
            _lastFolder = Path.GetDirectoryName(Path.GetFullPath(dialog.FileName));
            string notes = report.Notes.Count == 0 ? string.Empty : "  " + string.Join(" ", report.Notes);
            Notice($"Exported {Path.GetFileName(dialog.FileName)}: {report.Pages} {(report.Pages == 1 ? "page" : "pages")}, PDF/UA-1 and PDF/A-2a, fonts {string.Join(", ", report.Fonts)}.{notes}");
        }
        catch (PdfExportException ex)
        {
            string detail = ex.Issues.Count == 0 ? ex.Message : ex.Message + "\n\n" + string.Join("\n", ex.Issues.Select(i => "•  " + i.Message));
            HueMessage.Show(this, "The PDF was not written", detail);
        }
    }

    // ── Dropping a file on the window ────────────────────────────────────────

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files && ConfirmDiscard())
        {
            OpenFile(files[0]);
        }
    }

    // ── Pictures in formats the app's own reader does not take ───────────────

    /// <summary>
    /// A picture the app cannot hold as it is, as PNG bytes, converted by Windows; null when it is not
    /// taken or Windows cannot read it. A file is known by its first bytes, not its name. A GIF, and a
    /// JPEG or PNG of an unusual kind (CMYK, say), is always taken and goes to Windows' decoder for
    /// that kind. Any other format is taken only with <paramref name="otherFormats"/>: the setting
    /// "Accept other picture formats", and never for a file Windows marks as downloaded. The app's
    /// files only hold PNG and JPEG.
    /// </summary>
    internal static byte[]? ToPng(byte[] data, bool otherFormats)
    {
        string? kind = ImageReader.KindOf(data);
        if (data.Length > ImageReader.LargestConvertible || (!otherFormats && !ImageReader.IsEverydayKind(kind)))
        {
            return null;
        }

        try
        {
            using var input = new MemoryStream(data, writable: false);
            const BitmapCreateOptions Options = BitmapCreateOptions.PreservePixelFormat;
            BitmapDecoder decoder = kind switch
            {
                "GIF" => new GifBitmapDecoder(input, Options, BitmapCacheOption.None),
                "JPEG" => new JpegBitmapDecoder(input, Options, BitmapCacheOption.None),
                "PNG" => new PngBitmapDecoder(input, Options, BitmapCacheOption.None),
                "BMP" => new BmpBitmapDecoder(input, Options, BitmapCacheOption.None),
                "TIFF" => new TiffBitmapDecoder(input, Options, BitmapCacheOption.None),
                _ => BitmapDecoder.Create(input, Options, BitmapCacheOption.None), // whichever installed codec knows the file
            };
            if (decoder.Frames.Count == 0)
            {
                return null;
            }

            // Its size first, from the file's header: a picture of more than 64 million pixels is not unpacked.
            var frame = decoder.Frames[0];
            if (frame.PixelWidth <= 0 || frame.PixelHeight <= 0 || (long)frame.PixelWidth * frame.PixelHeight > 64L * 1024 * 1024)
            {
                return null;
            }

            var converted = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(converted));
            using var output = new MemoryStream();
            encoder.Save(output);
            byte[] png = output.ToArray();
            return ImageReader.Problem(png) is null ? png : null;
        }
        catch (Exception ex) when (ex is NotSupportedException or FormatException or IOException or InvalidOperationException or ArgumentException
                                       or System.Runtime.InteropServices.COMException or OverflowException or OutOfMemoryException
                                       or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
