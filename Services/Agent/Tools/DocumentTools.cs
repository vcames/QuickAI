using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
namespace QuickAI.Services.Agent.Tools
{
    public class DocumentTools
    {
        private readonly SecurityManager _security;
        public DocumentTools(SecurityManager security) => _security = security;
        // Read paragraph text only after confirming the path and document type are allowed.
        public Task<string> ReadDocxAsync(string path)
        {
            if (!_security.IsPathAllowed(path)) return Task.FromResult("Error: Access Denied.");
            if (!File.Exists(path)) return Task.FromResult("Error: File not found.");
            if (!path.EndsWith(".docx", StringComparison.OrdinalIgnoreCase)) return Task.FromResult("Error: Only .docx files are supported.");
            try
            {
                using var wordDoc = WordprocessingDocument.Open(path, false);
                var body = wordDoc.MainDocumentPart?.Document?.Body;
                if (body == null) return Task.FromResult("Error: Empty or invalid document.");
                var text = new System.Text.StringBuilder();
                foreach (var para in body.Elements<Paragraph>())
                {
                    text.AppendLine(string.Join("", para.Elements<Run>().Select(r => r.InnerText)));
                }
                return Task.FromResult(text.ToString().Trim());
            }
            catch (Exception ex)
            {
                return Task.FromResult($"Error: Failed to read DOCX. {ex.Message}");
            }
        }
        public Task<string> UpdateDocxAsync(string path, string findText, string replaceText, bool appendIfNotFound = false, string? initialContent = null)
        {
            // Enforce write permissions before creating or modifying a Word document.
            var (allowed, error) = _security.CheckWritePermission(path);
            if (!allowed) return Task.FromResult($"Error: {error}");
            bool found = false;
            try
            {
                if (!File.Exists(path))
                {
                    using var wordDoc = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
                    var mainPart = wordDoc.AddMainDocumentPart();
                    mainPart.Document = new Document();
                    var body = mainPart.Document.AppendChild(new Body());
                    if (!string.IsNullOrEmpty(initialContent))
                    {
                        foreach (var line in initialContent.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None))
                        {
                            body.AppendChild(new Paragraph(new Run(new Text(line))));
                        }
                    }
                    else
                    {
                        body.AppendChild(new Paragraph(new Run(new Text(" "))));
                    }
                    wordDoc.Save();
                    return Task.FromResult($"Success: Created new document '{Path.GetFileName(path)}'.");
                }
                using (var wordDoc = WordprocessingDocument.Open(path, true))
                {
                    var body = wordDoc.MainDocumentPart?.Document?.Body;
                    if (body == null) return Task.FromResult("Error: Invalid document.");
                    foreach (var para in body.Elements<Paragraph>())
                    {
                        foreach (var run in para.Elements<Run>())
                        {
                            var textElem = run.Elements<Text>().FirstOrDefault();
                            if (textElem != null && textElem.Text != null && textElem.Text.Contains(findText))
                            {
                                textElem.Text = textElem.Text.Replace(findText, replaceText);
                                found = true;
                            }
                        }
                    }
                    if (!found && appendIfNotFound && !string.IsNullOrEmpty(replaceText))
                    {
                        body.AppendChild(new Paragraph(new Run(new Text($"\n\n{replaceText}"))));
                    }
                    wordDoc.MainDocumentPart?.Document.Save();
                }
                return Task.FromResult(found 
                    ? $"Success: Replaced '{findText}' with '{replaceText}' in {Path.GetFileName(path)}." 
                    : $"Info: '{findText}' not found. Appended to the end of the document.");
            }
            catch (IOException ex) when (ex.Message.Contains("being used by another process") || ex.Message.Contains("used by another process"))
            {
                return Task.FromResult($"Error: The file '{Path.GetFileName(path)}' is currently open in another application. Please close the file and try again.");
            }
            catch (Exception ex)
            {
                return Task.FromResult($"Error: Failed to process DOCX. {ex.Message}");
            }
        }
    }
}