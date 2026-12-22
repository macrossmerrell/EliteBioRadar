using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace EliteBioRadar
{
    // The Totals tab: this trip beside lifetime, then the trips that "Start New Trip" has put away.
    public partial class ScanLogWindow
    {
        private TotalsHistory? _totals;
        private bool _totalsReading;

        // The journals are read again each time the tab is opened; the last figures stay on screen meanwhile.
        private async void RenderTotals()
        {
            if (_totalsReading) return;
            _totalsReading = true;
            if (_totals == null)
            {
                totalsStack.Children.Clear();
                totalsStack.Children.Add(TotalsText("Reading journals…", Color(0x4c, 0x73, 0x73), 12));
            }
            else DrawTotals(_totals);
            try
            {
                var dir = EliteWatcherService.GetJournalDirectory();
                _totals = await Task.Run(() => TotalsHistory.Read(dir));
            }
            catch (Exception ex) { Log.Write($"Totals: {ex.Message}"); }
            _totalsReading = false;
            DrawTotals(_totals ??= new TotalsHistory());
        }

        private void DrawTotals(TotalsHistory totals)
        {
            var head = Color(0x00, 0xe5, 0xff); var dim = Color(0x4c, 0x73, 0x73); var text = Color(0x88, 0xbb, 0xbb);
            var scanInk = Color(0xf2, 0xb8, 0x4b); var bioInk = Color(0x7d, 0xff, 0xb0); var sum = Color(0xcf, 0xea, 0xea);
            var since = TripTracker.TripStartUtc;
            double tripScans = TripTracker.TripTotal, lifeScans = totals.Bodies.Sum(b => b.Value);
            long tripBio = totals.Species.Where(s => s.At >= since).Sum(s => s.Value), lifeBio = totals.Species.Sum(s => s.Value);
            static string Money(double v) => PayoutData.FormatCredits((long)v);

            totalsStack.Children.Clear();
            var grid = TotalsGrid();
            TotalsRow(grid, ("", dim, 11), ("THIS TRIP", head, 12), ("LIFETIME", head, 12));
            TotalsRow(grid, ("System scans", text, 13), (Money(tripScans), scanInk, 17), (Money(lifeScans), scanInk, 17));
            TotalsRow(grid, ("   bodies", dim, 12), (TripTracker.TripBodyCount.ToString("N0"), text, 12), (totals.Bodies.Count.ToString("N0"), text, 12));
            TotalsRow(grid, ("Biology", text, 13), (Money(tripBio), bioInk, 17), (Money(lifeBio), bioInk, 17));
            TotalsRow(grid, ("   species", dim, 12), (totals.Species.Count(s => s.At >= since).ToString("N0"), text, 12), (totals.Species.Count.ToString("N0"), text, 12));
            totalsStack.Children.Add(grid);

            var total = TotalsGrid();
            TotalsRow(total, ("Total", text, 13), (Money(tripScans + tripBio), sum, 17), (Money(lifeScans + lifeBio), sum, 17));
            totalsStack.Children.Add(new Border { BorderBrush = Color(0x1a, 0x44, 0x44), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 6, 0, 0), Child = total, Width = 620, HorizontalAlignment = HorizontalAlignment.Left });
            totalsStack.Children.Add(TotalsText($"This trip started {since.ToLocalTime():d MMM yyyy, HH:mm}. Values are estimates of what you scanned, from the journals on this PC.", dim, 11, new Thickness(0, 10, 0, 18)));

            totalsStack.Children.Add(TotalsText("PAST TRIPS", dim, 11, new Thickness(0, 0, 0, 6)));
            var past = TripTracker.History;
            if (past.Count == 0) { totalsStack.Children.Add(TotalsText("None yet. Start New Trip on the System Scan window saves the current one here.", dim, 12)); return; }
            var list = TotalsGrid();
            foreach (var trip in past.OrderByDescending(t => t.EndUtc))
            {
                long bio = totals.Species.Where(s => s.At >= trip.StartUtc && s.At < trip.EndUtc).Sum(s => s.Value);
                TotalsRow(list, ($"{trip.StartUtc.ToLocalTime():d MMM yy} – {trip.EndUtc.ToLocalTime():d MMM yy}", text, 12),
                    ($"scans {Money(trip.ScanTotal)}", scanInk, 12), ($"bio {Money(bio)}", bioInk, 12));
            }
            totalsStack.Children.Add(list);
        }

        private static TextBlock TotalsText(string text, Brush ink, double size, Thickness margin = default) =>
            new() { Text = text, Foreground = ink, FontSize = size, Margin = margin, TextWrapping = TextWrapping.Wrap };

        private static Grid TotalsGrid()
        {
            var grid = new Grid { Width = 620, HorizontalAlignment = HorizontalAlignment.Left };
            foreach (var width in new[] { 1.2, 1.0, 1.0 }) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width, GridUnitType.Star) });
            return grid;
        }

        private static void TotalsRow(Grid grid, params (string Text, Brush Ink, double Size)[] cells)
        {
            int row = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int i = 0; i < cells.Length; i++)
            {
                var block = new TextBlock { Text = cells[i].Text, Foreground = cells[i].Ink, FontSize = cells[i].Size, Margin = new Thickness(0, 3, 0, 3),
                    VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = i == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right };
                Grid.SetRow(block, row); Grid.SetColumn(block, i);
                grid.Children.Add(block);
            }
        }

        private void TabTotals_Click(object sender, System.Windows.Input.MouseButtonEventArgs e) => SelectTab("totals");
    }
}
