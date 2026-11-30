using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;
using QuickAI.Services;

namespace QuickAI
{
    /// <summary>
    /// Token statistics with per-model cost. Costs are computed on the fly from the current price
    /// book, so editing a price immediately re-prices the whole history instead of leaving stale
    /// numbers behind.
    /// </summary>
    public partial class TokenUsageWindow : Window
    {
        private readonly TokenUsageService _tokenService;
        private readonly ModelPriceService _priceService = new ModelPriceService();

        // Chart cache, rebuilt whenever the date range changes.
        private List<ChartPoint> _chartPoints = new List<ChartPoint>();
        private readonly List<string> _chartModels = new List<string>();
        private readonly List<Brush> _modelBrushes = new List<Brush>();
        private bool _chartHasAnyPrice;

        /// <summary>At most one week per screen; narrowed further when the window is narrow.</summary>
        private const int MaxDaysPerPage = 7;
        private const double MinGroupWidth = 46;

        private int _chartStartIndex = -1;   // requested first day; -1 means "newest page"
        private int _chartResolvedStart;     // first day actually drawn
        private int _chartResolvedSize = 7;  // days actually drawn

        private sealed class ChartPoint
        {
            public string Label = "";
            public readonly Dictionary<string, int> ByModel = new Dictionary<string, int>();
            public int TotalTokens;
            public double Cost;
        }

        private static readonly Color[] ChartPalette =
        {
            Color.FromRgb(0x3B, 0x82, 0xF6), // blue
            Color.FromRgb(0x10, 0xB9, 0x81), // green
            Color.FromRgb(0x8B, 0x5C, 0xF6), // violet
            Color.FromRgb(0xF5, 0x9E, 0x0B), // amber
            Color.FromRgb(0xEF, 0x44, 0x44), // red
            Color.FromRgb(0x06, 0xB6, 0xD4), // cyan
            Color.FromRgb(0xEC, 0x48, 0x99), // pink
            Color.FromRgb(0x84, 0xCC, 0x16), // lime
        };

        public TokenUsageWindow(TokenUsageService tokenService, Window owner)
        {
            InitializeComponent();
            Owner = owner;
            _tokenService = tokenService;
            EndDatePicker.SelectedDate = DateTime.Today;
            StartDatePicker.SelectedDate = DateTime.Today.AddDays(-27);
            for (int i = 0; i < ChartPalette.Length; i++)
                _modelBrushes.Add(new SolidColorBrush(ChartPalette[i]));
            LoadData();
        }

        // Refresh the selected date range and summary in all statistics tabs.
        private void Refresh_Click(object sender, RoutedEventArgs e)
        {
            LoadData();
        }

        private void Reset_Click(object sender, RoutedEventArgs e)
        {
            var result = CustomMessageBox.Show(this,
                "Are you sure you want to delete ALL token usage statistics? This action cannot be undone.",
                "Confirm Reset",
                MessageBoxType.Confirm);
            if (result == true)
            {
                try
                {
                    _tokenService.ClearAllRecords();
                    CustomMessageBox.Show(this, "All statistics have been cleared successfully.", "Success", MessageBoxType.Info);
                    LoadData();
                }
                catch (Exception ex)
                {
                    CustomMessageBox.Show(this, $"Failed to clear data: {ex.Message}", "Error", MessageBoxType.Error);
                }
            }
        }

        private void Export_Click(object sender, RoutedEventArgs e)
        {
            // Export the data shown in the active tab to a CSV file.
            var saveFileDialog = new SaveFileDialog
            {
                Filter = "CSV Files (*.csv)|*.csv",
                DefaultExt = ".csv",
                FileName = $"TokenUsage_Export_{DateTime.Now:yyyyMMdd_HHmmss}.csv"
            };
            if (saveFileDialog.ShowDialog() == true)
            {
                try
                {
                    string csvContent = GenerateCsvData();
                    File.WriteAllText(saveFileDialog.FileName, csvContent, Encoding.UTF8);
                    CustomMessageBox.Show(this, "Data exported successfully!", "Success", MessageBoxType.Info);
                }
                catch (Exception ex)
                {
                    CustomMessageBox.Show(this, $"Failed to export data: {ex.Message}", "Error", MessageBoxType.Error);
                }
            }
        }

        private string GenerateCsvData()
        {
            var sb = new StringBuilder();
            if (MainTabControl.SelectedItem is TabItem selectedTab)
            {
                string header = selectedTab.Header?.ToString() ?? "";
                if (header.Contains("Daily"))
                {
                    sb.AppendLine("Model,Date,Total Tokens,Cost");
                    var data = DailyDataGrid.ItemsSource as List<DailyStat>;
                    if (data != null)
                    {
                        foreach (var item in data)
                        {
                            sb.AppendLine($"\"{item.ModelName}\",\"{item.Date}\",{item.TotalTokens},\"{item.CostText}\"");
                        }
                    }
                }
                else if (header.Contains("Monthly"))
                {
                    sb.AppendLine("Model,Month,Total Tokens,Cost");
                    var data = MonthlyDataGrid.ItemsSource as List<MonthlyStat>;
                    if (data != null)
                    {
                        foreach (var item in data)
                        {
                            sb.AppendLine($"\"{item.ModelName}\",\"{item.Month}\",{item.TotalTokens},\"{item.CostText}\"");
                        }
                    }
                }
                else if (header.Contains("Session"))
                {
                    sb.AppendLine("Model,Session Name,Last Active,Total Tokens,Cost");
                    var data = SessionDataGrid.ItemsSource as List<SessionStat>;
                    if (data != null)
                    {
                        foreach (var item in data)
                        {
                            string safeModel = $"\"{item.ModelName.Replace("\"", "\"\"")}\"";
                            string safeName = $"\"{item.SessionName.Replace("\"", "\"\"")}\"";
                            string safeLastActive = $"\"{item.LastActive}\"";
                            sb.AppendLine($"{safeModel},{safeName},{safeLastActive},{item.TotalTokens},\"{item.CostText}\"");
                        }
                    }
                }
                else if (header.Contains("Model"))
                {
                    sb.AppendLine("Model Name,Total Tokens,Cost");
                    var data = ModelDataGrid.ItemsSource as List<ModelStat>;
                    if (data != null)
                    {
                        foreach (var item in data)
                        {
                            string safeModel = $"\"{item.ModelName.Replace("\"", "\"\"")}\"";
                            sb.AppendLine($"{safeModel},{item.TotalTokens},\"{item.CostText}\"");
                        }
                    }
                }
                else if (header.Contains("Chart"))
                {
                    sb.AppendLine("Date,Total Tokens,Cost");
                    foreach (var point in _chartPoints)
                    {
                        sb.AppendLine($"\"{point.Label}\",{point.TotalTokens},\"{point.Cost.ToString("0.######", CultureInfo.InvariantCulture)}\"");
                    }
                }
            }
            return sb.ToString();
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            this.Close();
        }

        private void TabControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (e.AddedItems.Count > 0)
            {
                UpdateSummary();
                if (ReferenceEquals(MainTabControl.SelectedItem, ChartTab)) DrawChart();
            }
        }

        private string FormatCost(double cost)
        {
            // Unpriced models must read as a plain 0 rather than a formatted money value.
            if (cost <= 0) return "0";
            return cost.ToString("0.0000", CultureInfo.InvariantCulture) + " " + _priceService.Currency;
        }

        private void LoadData()
        {
            // Load daily, monthly, and per-session totals for the current date range.
            if (!StartDatePicker.SelectedDate.HasValue || !EndDatePicker.SelectedDate.HasValue) return;
            var start = StartDatePicker.SelectedDate.Value;
            var end = EndDatePicker.SelectedDate.Value;

            var daily = _tokenService.GetDailyStats(start, end);
            foreach (var row in daily) row.CostText = FormatCost(_priceService.CalculateCost(row.ModelName, row.InputTokens, row.OutputTokens));

            var monthly = _tokenService.GetMonthlyStats(start, end);
            foreach (var row in monthly) row.CostText = FormatCost(_priceService.CalculateCost(row.ModelName, row.InputTokens, row.OutputTokens));

            var sessions = _tokenService.GetSessionStats(start, end);
            foreach (var row in sessions) row.CostText = FormatCost(_priceService.CalculateCost(row.ModelName, row.InputTokens, row.OutputTokens));

            var models = _tokenService.GetModelStats(start, end);
            foreach (var row in models) row.CostText = FormatCost(_priceService.CalculateCost(row.ModelName, row.InputTokens, row.OutputTokens));

            DailyDataGrid.ItemsSource = daily;
            MonthlyDataGrid.ItemsSource = monthly;
            SessionDataGrid.ItemsSource = sessions;
            ModelDataGrid.ItemsSource = models;

            // A new date range always opens on the newest page.
            _chartStartIndex = -1;
            PrepareChartData(daily, start, end);
            UpdateSummary();
            if (ReferenceEquals(MainTabControl.SelectedItem, ChartTab)) DrawChart();
        }

        private void UpdateSummary()
        {
            if (MainTabControl.SelectedItem is TabItem selectedTab)
            {
                string header = selectedTab.Header?.ToString() ?? "";
                string estimatedNote = "";
                if (StartDatePicker.SelectedDate.HasValue && EndDatePicker.SelectedDate.HasValue)
                {
                    int estimated = _tokenService.CountEstimatedRecords(StartDatePicker.SelectedDate.Value, EndDatePicker.SelectedDate.Value);
                    if (estimated > 0) estimatedNote = $" | ⚠️ {estimated} record(s) estimated";
                }

                if (header.Contains("Daily"))
                {
                    var data = DailyDataGrid.ItemsSource as List<DailyStat>;
                    if (data != null && data.Any())
                    {
                        int total = data.Sum(d => d.TotalTokens);
                        int count = data.Count;
                        SummaryText.Text = $"📊 Summary: {count} Day(s) | Total Tokens: {total:N0} | Avg/Day: {(total / count):N0}{estimatedNote}";
                    }
                    else SummaryText.Text = "📊 Summary: No data available for the selected range.";
                }
                else if (header.Contains("Monthly"))
                {
                    var data = MonthlyDataGrid.ItemsSource as List<MonthlyStat>;
                    if (data != null && data.Any())
                    {
                        int total = data.Sum(m => m.TotalTokens);
                        int count = data.Count;
                        SummaryText.Text = $"📊 Summary: {count} Month(s) | Total Tokens: {total:N0} | Avg/Month: {(total / count):N0}{estimatedNote}";
                    }
                    else SummaryText.Text = "📊 Summary: No data available for the selected range.";
                }
                else if (header.Contains("Session"))
                {
                    var data = SessionDataGrid.ItemsSource as List<SessionStat>;
                    if (data != null && data.Any())
                    {
                        int total = data.Sum(s => s.TotalTokens);
                        int count = data.Count;
                        SummaryText.Text = $"📊 Summary: {count} Session(s) | Total Tokens: {total:N0} | Avg/Session: {(total / count):N0}{estimatedNote}";
                    }
                    else SummaryText.Text = "📊 Summary: No data available for the selected range.";
                }
                else if (header.Contains("Model"))
                {
                    var data = ModelDataGrid.ItemsSource as List<ModelStat>;
                    if (data != null && data.Any())
                    {
                        int total = data.Sum(m => m.TotalTokens);
                        SummaryText.Text = $"📊 Summary: {data.Count} Model(s) used | Total Tokens: {total:N0} | Avg/Model: {(total / data.Count):N0}{estimatedNote}";
                    }
                    else SummaryText.Text = "📊 Summary: No data available for the selected range.";
                }
                else if (header.Contains("Chart"))
                {
                    if (_chartPoints.Count > 0)
                    {
                        int total = _chartPoints.Sum(p => p.TotalTokens);
                        double cost = _chartPoints.Sum(p => p.Cost);
                        SummaryText.Text = $"📊 Summary: {_chartPoints.Count} day(s) in range | Total Tokens: {total:N0} | Total Cost: {FormatCost(cost)}{estimatedNote}";
                    }
                    else SummaryText.Text = "📊 Summary: No data available for the selected range.";
                }
            }
        }

        // ------------------------------------------------------------------
        // Chart
        // ------------------------------------------------------------------

        private void ChartCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (ReferenceEquals(MainTabControl.SelectedItem, ChartTab)) DrawChart();
        }

        private void ChartPrev_Click(object sender, RoutedEventArgs e)
        {
            int newStart = Math.Max(0, _chartResolvedStart - _chartResolvedSize);
            if (newStart == _chartResolvedStart) return;
            _chartStartIndex = newStart;
            DrawChart();
        }

        private void ChartNext_Click(object sender, RoutedEventArgs e)
        {
            int lastStart = ChartLastPageStart(_chartResolvedSize);
            if (_chartResolvedStart >= lastStart) return;
            int newStart = Math.Min(lastStart, _chartResolvedStart + _chartResolvedSize);
            // Reaching the newest page re-pins the view so it keeps following new data.
            _chartStartIndex = newStart >= lastStart ? -1 : newStart;
            DrawChart();
        }

        /// <summary>First day index of the final page, aligned to the start of the range.</summary>
        private int ChartLastPageStart(int pageSize)
        {
            int size = Math.Max(1, pageSize);
            int totalPages = Math.Max(1, (int)Math.Ceiling(_chartPoints.Count / (double)size));
            return (totalPages - 1) * size;
        }

        /// <summary>Updates the date span, the page counter and the arrow availability.</summary>
        private void UpdateChartRangeLabel(List<ChartPoint> page, int startIndex, int lastStart)
        {
            if (page.Count == 0)
            {
                ChartRangeText.Text = "—";
                ChartPrevButton.IsEnabled = false;
                ChartNextButton.IsEnabled = false;
                return;
            }

            int size = Math.Max(1, _chartResolvedSize);
            int totalPages = Math.Max(1, (int)Math.Ceiling(_chartPoints.Count / (double)size));
            int currentPage = (startIndex / size) + 1;
            string span = page.Count == 1 ? page[0].Label : $"{page[0].Label} → {page[page.Count - 1].Label}";
            ChartRangeText.Text = $"{span}   ({page.Count} day{(page.Count == 1 ? "" : "s")} · page {currentPage}/{totalPages})";
            ChartPrevButton.IsEnabled = startIndex > 0;
            ChartNextButton.IsEnabled = startIndex < lastStart;
        }

        /// <summary>
        /// Builds one point per calendar day across the selected range, filling days without
        /// usage with zeros so every page shows an evenly spaced window. The chart itself only
        /// ever draws a few of these at a time, so the data volume never affects readability.
        /// </summary>
        private void PrepareChartData(List<DailyStat> daily, DateTime start, DateTime end)
        {
            _chartPoints = new List<ChartPoint>();
            _chartModels.Clear();
            _chartHasAnyPrice = false;

            var byDate = new Dictionary<string, List<DailyStat>>(StringComparer.Ordinal);
            if (daily != null)
            {
                foreach (var row in daily)
                {
                    if (!byDate.TryGetValue(row.Date, out var bucket))
                    {
                        bucket = new List<DailyStat>();
                        byDate[row.Date] = bucket;
                    }
                    bucket.Add(row);
                    if (_priceService.HasPrice(row.ModelName)) _chartHasAnyPrice = true;
                    if (!_chartModels.Contains(row.ModelName)) _chartModels.Add(row.ModelName);
                }
            }

            DateTime first = start.Date;
            DateTime last = end.Date;
            if (last < first) return;

            for (DateTime day = first; day <= last; day = day.AddDays(1))
            {
                string key = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                var point = new ChartPoint { Label = key };
                if (byDate.TryGetValue(key, out var rows))
                {
                    foreach (var row in rows)
                    {
                        if (!point.ByModel.ContainsKey(row.ModelName)) point.ByModel[row.ModelName] = 0;
                        point.ByModel[row.ModelName] += row.TotalTokens;
                        point.TotalTokens += row.TotalTokens;
                        point.Cost += _priceService.CalculateCost(row.ModelName, row.InputTokens, row.OutputTokens);
                    }
                }
                _chartPoints.Add(point);
            }
        }

        private void DrawChart()
        {
            var canvas = ChartCanvas;
            canvas.Children.Clear();
            ChartHint.Visibility = Visibility.Collapsed;

            double width = canvas.ActualWidth;
            double height = canvas.ActualHeight;
            if (width < 160 || height < 120) return;

            if (_chartPoints.Count == 0)
            {
                ChartHint.Text = "No data in the selected range";
                ChartHint.Visibility = Visibility.Visible;
                ChartRangeText.Text = "—";
                ChartPrevButton.IsEnabled = false;
                ChartNextButton.IsEnabled = false;
                return;
            }

            const double leftPad = 66;
            const double rightPad = 66;
            const double topPad = 46;
            const double bottomPad = 54;
            double plotW = width - leftPad - rightPad;
            double plotH = height - topPad - bottomPad;
            if (plotW < 40 || plotH < 40) return;

            // One week per screen; a narrow window shrinks that to fewer days.
            int pageSize = Math.Min(MaxDaysPerPage, Math.Max(1, (int)Math.Floor(plotW / MinGroupWidth)));
            int lastStart = ChartLastPageStart(pageSize);
            int startIndex = _chartStartIndex < 0 ? lastStart : (_chartStartIndex / pageSize) * pageSize;
            if (startIndex > lastStart) startIndex = lastStart;
            if (startIndex < 0) startIndex = 0;
            var points = _chartPoints.Skip(startIndex).Take(pageSize).ToList();
            _chartResolvedStart = startIndex;
            _chartResolvedSize = pageSize;
            UpdateChartRangeLabel(points, startIndex, lastStart);

            double maxTokens = points.Max(p => (double)p.TotalTokens);
            double maxCost = points.Max(p => p.Cost);
            if (maxTokens <= 0) maxTokens = 1;
            double tokenAxisMax = NiceMax(maxTokens);
            double costAxisMax = NiceMax(maxCost > 0 ? maxCost : 1);

            var gridBrush = new SolidColorBrush(Color.FromRgb(0xE5, 0xE7, 0xEB));
            var axisBrush = new SolidColorBrush(Color.FromRgb(0xD1, 0xD5, 0xDB));
            var labelBrush = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80));
            var costBrush = _chartHasAnyPrice
                ? new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B))
                : new SolidColorBrush(Color.FromRgb(0xBD, 0xC1, 0xC7));

            const int ticks = 4;
            for (int i = 0; i <= ticks; i++)
            {
                double y = topPad + plotH - (plotH * i / ticks);
                canvas.Children.Add(new Line
                {
                    X1 = leftPad, Y1 = y, X2 = leftPad + plotW, Y2 = y,
                    Stroke = gridBrush, StrokeThickness = 1
                });
                AddText(canvas, (costAxisMax * i / ticks).ToString("0.###", CultureInfo.InvariantCulture),
                    leftPad - 8, y - 7, 10, labelBrush, 1);
                AddText(canvas, FormatCompact(tokenAxisMax * i / ticks),
                    leftPad + plotW + 8, y - 7, 10, labelBrush, 0);
            }

            canvas.Children.Add(new Line
            {
                X1 = leftPad, Y1 = topPad + plotH, X2 = leftPad + plotW, Y2 = topPad + plotH,
                Stroke = axisBrush, StrokeThickness = 1
            });

            // Grouped bars: one bar per model per date, grouped under the date.
            int groups = points.Count;
            double groupW = plotW / Math.Max(1, groups);
            int modelCount = Math.Max(1, _chartModels.Count);
            double usableGroupW = groupW * 0.72;
            double barSlot = usableGroupW / modelCount;

            for (int g = 0; g < groups; g++)
            {
                var point = points[g];
                double groupLeft = leftPad + g * groupW + (groupW - usableGroupW) / 2;
                for (int m = 0; m < _chartModels.Count; m++)
                {
                    if (!point.ByModel.TryGetValue(_chartModels[m], out int tokens) || tokens <= 0) continue;
                    double barH = plotH * tokens / tokenAxisMax;
                    var bar = new Rectangle
                    {
                        Width = Math.Max(1, barSlot - 1),
                        Height = Math.Max(1, barH),
                        Fill = _modelBrushes[m % _modelBrushes.Count],
                        RadiusX = 2,
                        RadiusY = 2,
                        ToolTip = $"{_chartModels[m]} · {point.Label}\n{tokens:N0} tokens"
                    };
                    Canvas.SetLeft(bar, groupLeft + m * barSlot);
                    Canvas.SetTop(bar, topPad + plotH - barH);
                    canvas.Children.Add(bar);
                }
            }

            // Cost line on the left axis.
            var linePoints = new PointCollection();
            for (int g = 0; g < groups; g++)
            {
                double px = leftPad + g * groupW + groupW / 2;
                double py = topPad + plotH - (plotH * points[g].Cost / costAxisMax);
                linePoints.Add(new Point(px, py));
            }
            canvas.Children.Add(new Polyline
            {
                Stroke = costBrush,
                StrokeThickness = 2,
                Points = linePoints,
                StrokeLineJoin = PenLineJoin.Round
            });
            foreach (var pt in linePoints)
            {
                var dot = new Ellipse { Width = 6, Height = 6, Fill = costBrush };
                Canvas.SetLeft(dot, pt.X - 3);
                Canvas.SetTop(dot, pt.Y - 3);
                canvas.Children.Add(dot);
            }

            // X axis labels, thinned out so they never overlap.
            int labelStep = Math.Max(1, (int)Math.Ceiling(groups / 8.0));
            for (int g = 0; g < groups; g += labelStep)
            {
                AddText(canvas, ShortDate(points[g].Label),
                    leftPad + g * groupW + groupW / 2, topPad + plotH + 8, 9, labelBrush, 0.5);
            }

            // Axis titles.
            AddText(canvas, $"Cost ({_priceService.Currency})", leftPad - 8, topPad - 20, 10, costBrush, 1);
            AddText(canvas, "Tokens", leftPad + plotW + 8, topPad - 20, 10, labelBrush, 0);

            DrawLegend(canvas, leftPad, 10, plotW, labelBrush);

            if (!_chartHasAnyPrice)
            {
                ChartHint.Text = "No price configured";
                ChartHint.Visibility = Visibility.Visible;
            }
        }

        private void DrawLegend(Canvas canvas, double startX, double startY, double maxWidth, Brush labelBrush)
        {
            double x = startX;
            double y = startY;
            for (int m = 0; m < _chartModels.Count; m++)
            {
                var label = new TextBlock { Text = _chartModels[m], FontSize = 10, Foreground = labelBrush };
                label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                double itemW = 14 + label.DesiredSize.Width + 12;
                if (x + itemW > startX + maxWidth && x > startX)
                {
                    x = startX;
                    y += 16;
                }
                var swatch = new Rectangle
                {
                    Width = 10, Height = 10, RadiusX = 2, RadiusY = 2,
                    Fill = _modelBrushes[m % _modelBrushes.Count]
                };
                Canvas.SetLeft(swatch, x);
                Canvas.SetTop(swatch, y + 1);
                canvas.Children.Add(swatch);
                Canvas.SetLeft(label, x + 13);
                Canvas.SetTop(label, y - 1);
                canvas.Children.Add(label);
                x += itemW;
            }
        }

        /// <summary>Adds a text label; anchor 0 = left edge, 0.5 = centered, 1 = right edge.</summary>
        private static void AddText(Canvas canvas, string text, double x, double y, double fontSize, Brush brush, double anchor)
        {
            var block = new TextBlock { Text = text, FontSize = fontSize, Foreground = brush };
            block.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(block, x - block.DesiredSize.Width * anchor);
            Canvas.SetTop(block, y);
            canvas.Children.Add(block);
        }

        private static string ShortDate(string label)
        {
            DateTime parsed;
            if (DateTime.TryParseExact(label, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
                return parsed.ToString("MM-dd", CultureInfo.InvariantCulture);
            return label;
        }

        private static string FormatCompact(double value)
        {
            if (value >= 1_000_000) return (value / 1_000_000).ToString("0.#", CultureInfo.InvariantCulture) + "M";
            if (value >= 1_000) return (value / 1_000).ToString("0.#", CultureInfo.InvariantCulture) + "K";
            return value.ToString("0", CultureInfo.InvariantCulture);
        }

        /// <summary>Rounds an axis maximum up to a 1/2/5 x 10^n step so ticks read cleanly.</summary>
        private static double NiceMax(double value)
        {
            if (value <= 0 || double.IsNaN(value) || double.IsInfinity(value)) return 1;
            double exponent = Math.Floor(Math.Log10(value));
            double magnitude = Math.Pow(10, exponent);
            double fraction = value / magnitude;
            double nice = fraction <= 1 ? 1 : fraction <= 2 ? 2 : fraction <= 5 ? 5 : 10;
            return nice * magnitude;
        }
    }
}
