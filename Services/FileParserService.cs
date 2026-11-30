using System;
using System.IO;
using System.Linq;
using System.Text;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using DocumentFormat.OpenXml.Spreadsheet;
using DocumentFormat.OpenXml.Presentation;
using A = DocumentFormat.OpenXml.Drawing;
namespace QuickAI.Services
{
    public static class FileParserService
    {
        // Extract readable text from supported plain-text and Office document formats.
        public static string ExtractText(string filePath)
        {
            if (!File.Exists(filePath)) return "[Error: File not found]";
            var ext = Path.GetExtension(filePath).ToLowerInvariant();
            try
            {
                if (ext == ".txt") return File.ReadAllText(filePath, Encoding.UTF8);
                if (ext == ".docx") 
                { 
                    using var doc = WordprocessingDocument.Open(filePath, false); 
                    return doc.MainDocumentPart?.Document.Body?.InnerText ?? "[Error: Empty or invalid DOCX]"; 
                }
                if (ext == ".xlsx") 
                {
                    var sb = new StringBuilder();
                    using var doc = SpreadsheetDocument.Open(filePath, false);
                    var sheet = doc.WorkbookPart?.Workbook.Sheets?.Elements<Sheet>().FirstOrDefault();
                    string? sheetId = sheet?.Id?.Value;
                    if (sheetId != null && doc.WorkbookPart != null && doc.WorkbookPart.GetPartById(sheetId) is WorksheetPart wsPart)
                    {
                        sb.Append(wsPart.Worksheet.InnerText); 
                    }
                    return sb.Length > 0 ? sb.ToString() : "[Error: Empty or invalid XLSX]";
                }
                if (ext == ".pptx") 
                {
                    var sb = new StringBuilder();
                    using var doc = PresentationDocument.Open(filePath, false);
                    if (doc.PresentationPart != null)
                    {
                        foreach (var slidePart in doc.PresentationPart.SlideParts) 
                        {
                            foreach (var text in slidePart.Slide.Descendants<A.Text>()) 
                            {
                                if (!string.IsNullOrWhiteSpace(text.Text))
                                    sb.AppendLine(text.Text);
                            }
                            sb.AppendLine("---");
                        }
                    }
                    return sb.Length > 0 ? sb.ToString() : "[Error: Empty or invalid PPTX]";
                }
                return $"[Error: Unsupported format '{ext}']";
            }
            catch (Exception ex) 
            { 
                return $"[Error: Extraction failed - {ex.Message}]"; 
            }
        }
    }
}