using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using Word = DocumentFormat.OpenXml.Wordprocessing;
using DocumentFormat.OpenXml.Spreadsheet;
using DocumentFormat.OpenXml.Presentation;
using A = DocumentFormat.OpenXml.Drawing;
namespace QuickAI.Services.Agent.Tools
{
    public class FileSystemTools
    {
        private readonly SecurityManager _security;
        public FileSystemTools(SecurityManager security) => _security = security;
        // Read text files and return a bounded preview unless full content is requested.
        public Task<string> ReadFileAsync(string path, bool fullContent = false)
        {
            if (!_security.IsPathAllowed(path)) return Task.FromResult("Error: Access Denied.");
            if (!File.Exists(path)) return Task.FromResult("Error: File not found.");
            var fileInfo = new FileInfo(path);
            if (fileInfo.Length > 50 * 1024) return Task.FromResult($"Error: File too large ({fileInfo.Length / 1024}KB). Max 50KB.");
            try
            {
                string ext = Path.GetExtension(path).ToLower();
                if (ext == ".docx" || ext == ".xlsx" || ext == ".pptx")
                {
                    return Task.FromResult($"Error: '{ext}' is a binary Office format. Please use the dedicated 'read_docx' tool for Word files.");
                }
                var content = File.ReadAllText(path);
                var charCount = content.Length;
                var lineCount = content.Split('\n').Length;
                if (!fullContent && charCount > 500)
                {
                    var preview = content.Substring(0, 200).Replace("\n", " ").Replace("\r", "");
                    return Task.FromResult($"Success: Read '{Path.GetFileName(path)}' ({charCount} chars, {lineCount} lines).\nPreview: {preview}...\n\nNote: To get full content for editing, call read_file again with full_content=true");
                }
                return Task.FromResult($"Success: Read '{Path.GetFileName(path)}' ({charCount} chars, {lineCount} lines).\nContent:\n{content}");
            }
            catch (Exception ex)
            {
                return Task.FromResult($"Error: Failed to read file. {ex.Message}");
            }
        }
        public async Task<string> WriteFileAsync(string path, string content)
        {
            // Check write authorization and preserve an existing file before replacing it.
            var (allowed, error) = _security.CheckWritePermission(path);
            if (!allowed) return $"Error: {error}";
            try
            {
                string backupMsg = "";
                if (File.Exists(path)) 
                {
                    string backupPath = path + ".backup";
                    File.Copy(path, backupPath, true);
                    backupMsg = $" (Original backed up as '{Path.GetFileName(backupPath)}')";
                }
                string ext = Path.GetExtension(path).ToLower();
                if (ext == ".docx") CreateDocx(path, content);
                else if (ext == ".xlsx") CreateXlsx(path, content);
                else if (ext == ".pptx") CreatePptx(path, content);
                else await File.WriteAllTextAsync(path, content);
                return $"Success: File '{Path.GetFileName(path)}' has been updated{backupMsg}.";
            }
            catch (IOException ex) when (ex.Message.Contains("being used by another process"))
            {
                return $"Error: The file '{Path.GetFileName(path)}' is currently open in another application. Please close it and try again.";
            }
            catch (Exception ex)
            {
                return $"Error: Failed to write file. {ex.Message}";
            }
        }
        public string OpenFile(string path)
        {
            if (!_security.IsPathAllowed(path)) return "Error: Access Denied.";
            if (!File.Exists(path)) return "Error: File not found.";
            try
            {
                Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
                return $"Success: Opened '{Path.GetFileName(path)}' with default application.";
            }
            catch (Exception ex)
            {
                return $"Error: Failed to open file. {ex.Message}";
            }
        }
        public string ListDirectory(string path)
        {
            // Limit displayed entries while retaining the complete directory counts.
            if (!_security.IsPathAllowed(path)) return "Error: Access Denied.";
            if (!Directory.Exists(path)) return "Error: Directory not found.";
            try
            {
                int maxDisplay = 30;
                var dirs = Directory.GetDirectories(path).Select(d => Path.GetFileName(d)).ToList();
                var files = Directory.GetFiles(path).Select(f => Path.GetFileName(f)).ToList();
                string dirsStr = dirs.Count > 0 
                    ? string.Join("\n", dirs.Take(maxDisplay)) + (dirs.Count > maxDisplay ? $"\n... and {dirs.Count - maxDisplay} more directories." : "")
                    : "None";
                string filesStr = files.Count > 0 
                    ? string.Join("\n", files.Take(maxDisplay)) + (files.Count > maxDisplay ? $"\n... and {files.Count - maxDisplay} more files." : "")
                    : "None";
                string result = $"Directory: {path}\n" +
                                $"Total Directories: {dirs.Count}\n" +
                                $"Total Files: {files.Count}\n" +
                                $"--- First {Math.Min(maxDisplay, dirs.Count)} Directories ---\n{dirsStr}\n" +
                                $"--- First {Math.Min(maxDisplay, files.Count)} Files ---\n{filesStr}\n" +
                                $"[Hint: If you need to search for a specific file, use 'read_file' or ask the user for the exact name.]";
                return result;
            }
            catch (Exception ex)
            {
                return $"Error: Failed to list directory. {ex.Message}";
            }
        }
        private void CreateDocx(string path, string content)
        {
            using var wordDoc = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
            var mainPart = wordDoc.AddMainDocumentPart();
            mainPart.Document = new Word.Document();
            var body = mainPart.Document.AppendChild(new Word.Body());
            foreach (var line in content.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None))
            {
                body.AppendChild(new Word.Paragraph(new Word.Run(new Word.Text(line))));
            }
            wordDoc.Save();
        }
        private void CreateXlsx(string path, string content)
        {
            using var spreadsheet = SpreadsheetDocument.Create(path, SpreadsheetDocumentType.Workbook);
            var workbookPart = spreadsheet.AddWorkbookPart();
            workbookPart.Workbook = new Workbook();
            var worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
            worksheetPart.Worksheet = new Worksheet(new SheetData());
            var sheets = workbookPart.Workbook.AppendChild(new Sheets());
            sheets.AppendChild(new Sheet() { Id = workbookPart.GetIdOfPart(worksheetPart), SheetId = 1, Name = "Sheet1" });
            var sheetData = worksheetPart.Worksheet.GetFirstChild<SheetData>()!;
            var lines = content.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
            uint rowIndex = 1;
            foreach (var line in lines)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var row = new Row() { RowIndex = rowIndex };
                var cell = new Cell() { CellReference = $"A{rowIndex}", DataType = CellValues.String };
                cell.CellValue = new CellValue(line);
                row.AppendChild(cell);
                sheetData.AppendChild(row);
                rowIndex++;
            }
            spreadsheet.Save();
        }
        private void CreatePptx(string path, string content)
        {
            using var presentation = PresentationDocument.Create(path, PresentationDocumentType.Presentation);
            var presentationPart = presentation.AddPresentationPart();
            presentationPart.Presentation = new Presentation();
            var slideMasterPart = presentationPart.AddNewPart<SlideMasterPart>();
            slideMasterPart.SlideMaster = new SlideMaster();
            var slideLayoutPart = slideMasterPart.AddNewPart<SlideLayoutPart>();
            slideLayoutPart.SlideLayout = new SlideLayout();
            var slidePart = presentationPart.AddNewPart<SlidePart>();
            slidePart.Slide = new Slide();
            var cSld = slidePart.Slide!.AppendChild(new DocumentFormat.OpenXml.Presentation.CommonSlideData(new DocumentFormat.OpenXml.Presentation.ShapeTree()))!;
            var sp = new DocumentFormat.OpenXml.Presentation.Shape(
                new DocumentFormat.OpenXml.Presentation.NonVisualShapeProperties(
                    new DocumentFormat.OpenXml.Drawing.NonVisualDrawingProperties() { Id = 1U, Name = "TextBox 1" },
                    new DocumentFormat.OpenXml.Drawing.NonVisualShapeDrawingProperties(new DocumentFormat.OpenXml.Drawing.ShapeLocks() { NoGrouping = true }),
                    new DocumentFormat.OpenXml.Presentation.ApplicationNonVisualDrawingProperties()),
                new DocumentFormat.OpenXml.Presentation.ShapeProperties(
                    new DocumentFormat.OpenXml.Drawing.Transform2D(
                        new DocumentFormat.OpenXml.Drawing.Offset() { X = 152400L, Y = 152400L },
                        new DocumentFormat.OpenXml.Drawing.Extents() { Cx = 5486400L, Cy = 2057400L }),
                    new DocumentFormat.OpenXml.Drawing.PresetGeometry(new DocumentFormat.OpenXml.Drawing.AdjustValueList()) { Preset = DocumentFormat.OpenXml.Drawing.ShapeTypeValues.Rectangle }),
                new DocumentFormat.OpenXml.Presentation.TextBody(
                    new DocumentFormat.OpenXml.Drawing.BodyProperties(),
                    new DocumentFormat.OpenXml.Drawing.ListStyle(),
                    new DocumentFormat.OpenXml.Drawing.Paragraph(
                        new DocumentFormat.OpenXml.Drawing.Run(
                            new DocumentFormat.OpenXml.Drawing.RunProperties() { Language = "en-US" },
                            new DocumentFormat.OpenXml.Drawing.Text() { Text = content }))));
            cSld!.ShapeTree!.AppendChild(sp);
            var slideList = presentationPart.Presentation!.AppendChild(new DocumentFormat.OpenXml.Presentation.SlideList())!;
            slideList.AppendChild(new DocumentFormat.OpenXml.Presentation.SlideId() { Id = 256U, RelationshipId = presentationPart.GetIdOfPart(slidePart)! });
            presentation.Save();
        }
    }
}