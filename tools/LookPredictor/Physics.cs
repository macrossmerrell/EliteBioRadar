// --physics: does starlight (star temperature, total flux) plus body conditions predict a body's look BETTER THAN ITS CLASS ALONE?
// Baseline = the mean of the same-class bodies. Model = that mean + a small ridge regression on the physical features, fitted to what the
// class mean leaves over. Leave-one-out, so each body is predicted without itself. Errors are in standard deviations of the descriptor.
// Run with --seen so only game-lit labels are used (the RIGHT-marked looks come from the app, which already tints by star colour).
static partial class P
{
    static int Physics(List<Body> bs, int perms, Random rng)
    {
        int n = bs.Count;
        var fn = new[] { "log flux", "log star temp", "body temp", "log pressure", "ice %", "metal %" };
        double?[][] raw = bs.Select(b => new double?[]
        {
            b.Flux.HasValue && b.Flux > 0 ? Math.Log10(b.Flux.Value) : null, b.StarTemp.HasValue && b.StarTemp > 0 ? Math.Log10(b.StarTemp.Value) : null,
            b.Temp, b.Press.HasValue ? Math.Log10(b.Press.Value + 1) : null, b.Ice, b.Metal,
        }).ToArray();
        int F = fn.Length;
        var X = new double[n][]; for (int i = 0; i < n; i++) X[i] = new double[F];
        for (int f = 0; f < F; f++)
        {
            var have = Enumerable.Range(0, n).Where(i => raw[i][f].HasValue).ToArray(); if (have.Length < 5) continue;
            double m = have.Average(i => raw[i][f]!.Value), s = Math.Sqrt(have.Sum(i => Math.Pow(raw[i][f]!.Value - m, 2)) / have.Length) + 1e-9;
            for (int i = 0; i < n; i++) X[i][f] = raw[i][f].HasValue ? (raw[i][f]!.Value - m) / s : 0;
        }
        var cls = bs.Select(b => b.Class).ToArray();
        var Y = Enumerable.Range(0, TNames.Length).Select(t => bs.Select(b => b.T[t]).ToArray()).ToArray();
        Console.WriteLine($"\n=== PHYSICS: leave-one-out error, class mean alone = 1.00; below 1 means starlight/conditions help ({n} bodies) ===");

        double Ratio(double[] y, int[] feats, double lambda)
        {
            double eb = 0, em = 0; int cnt = 0;
            for (int i = 0; i < n; i++)
            {
                var tr = Enumerable.Range(0, n).Where(j => j != i && cls[j] == cls[i]).ToArray();
                if (tr.Length < 3) continue;
                double cm = tr.Average(j => y[j]);
                // fit on every other body, residual from its own class mean
                var all = Enumerable.Range(0, n).Where(j => j != i).ToArray();
                var cmean = all.GroupBy(j => cls[j]).ToDictionary(g => g.Key, g => g.Average(j => y[j]));
                int k = feats.Length;
                var A = new double[k, k]; var v = new double[k];
                foreach (var j in all)
                {
                    double r = y[j] - cmean[cls[j]];
                    for (int a = 0; a < k; a++) { v[a] += X[j][feats[a]] * r; for (int c = 0; c < k; c++) A[a, c] += X[j][feats[a]] * X[j][feats[c]]; }
                }
                for (int a = 0; a < k; a++) A[a, a] += lambda;
                var w = Solve(A, v);
                double pred = cm; for (int a = 0; a < k; a++) pred += w[a] * X[i][feats[a]];
                eb += (cm - y[i]) * (cm - y[i]); em += (pred - y[i]) * (pred - y[i]); cnt++;
            }
            return cnt == 0 ? 1 : Math.Sqrt(em / eb);
        }
        double[] PermWithinClass(double[] y)
        {
            var o = (double[])y.Clone();
            foreach (var g in Enumerable.Range(0, n).GroupBy(i => cls[i]))
            { var idx = g.ToArray(); var vals = idx.Select(i => y[i]).OrderBy(_ => rng.Next()).ToArray(); for (int q = 0; q < idx.Length; q++) o[idx[q]] = vals[q]; }
            return o;
        }
        int pp = Math.Min(perms, 200);
        Console.WriteLine("single feature (ratio, permutation p):");
        Console.WriteLine("  " + "feature".PadRight(16) + string.Join("", TNames.Select(t => t.Split('(')[0].PadLeft(14))));
        var sets = Enumerable.Range(0, F).Select(f => (fn[f], new[] { f })).Append(("ALL features", Enumerable.Range(0, F).ToArray())).Append(("starlight only", new[] { 0, 1 })).ToList();
        foreach (var (name, fs) in sets)
        {
            var sb = new System.Text.StringBuilder("  " + name.PadRight(16));
            for (int t = 0; t < TNames.Length; t++)
            {
                double obs = Ratio(Y[t], fs, 8); int le = 0;
                for (int p = 0; p < pp; p++) if (Ratio(PermWithinClass(Y[t]), fs, 8) <= obs) le++;
                sb.Append($"{obs,7:0.00} {(le + 1.0) / (pp + 1),5:0.00} ");
            }
            Console.WriteLine(sb);
        }
        return 0;
    }

    static double[] Solve(double[,] A, double[] b)
    {
        int k = b.Length; var M = new double[k, k + 1];
        for (int i = 0; i < k; i++) { for (int j = 0; j < k; j++) M[i, j] = A[i, j]; M[i, k] = b[i]; }
        for (int c = 0; c < k; c++)
        {
            int p = c; for (int r = c + 1; r < k; r++) if (Math.Abs(M[r, c]) > Math.Abs(M[p, c])) p = r;
            for (int j = 0; j <= k; j++) (M[c, j], M[p, j]) = (M[p, j], M[c, j]);
            double d = M[c, c]; if (Math.Abs(d) < 1e-12) continue;
            for (int r = 0; r < k; r++) if (r != c) { double f = M[r, c] / d; for (int j = c; j <= k; j++) M[r, j] -= f * M[c, j]; }
        }
        var x = new double[k]; for (int i = 0; i < k; i++) x[i] = Math.Abs(M[i, i]) < 1e-12 ? 0 : M[i, k] / M[i, i];
        return x;
    }
}
