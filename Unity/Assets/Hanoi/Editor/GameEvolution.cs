using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Plan GAME step 5: evolutionary game (EGT) on top of the traffic simulation. A generation = egtMinutes of traffic with the
/// current strategy shares; each strategy gets a cost in seconds per approach from what happened, then the shares follow the
/// exponential replicator x_i <- x_i exp(-eta cost_i) / sum, mixed with egtMutation of uniform (no strategy dies out for good).
///  - RedLight: {comply, run red lights} at a signalled junction: cost = red wait + P(caught) x fine x runs + near-miss cost x
///    (emergency brakes + entries with PET under petSerious), all per stop-line pass. Is running red an ESS? Depends on egtCatch.
///  - Levels: {L0, L1, L2, L3} at unsignalised junctions: cost = wait + near-miss cost x near misses, per junction approach.
/// The TrafficSystem's own scene state is overwritten (Restart / Simulate): callers reload the scene afterwards.
/// </summary>
public static class GameEvolution
{
    public enum Mode { RedLight, Levels }

    public class Result
    {
        public Mode mode;
        public string[] names;
        public readonly List<float[]> shares = new List<float[]>(), costs = new List<float[]>();   // per generation (shares before it)
        public readonly List<int[]> samples = new List<int[]>();
    }

    public static string[] Names(Mode m) => m == Mode.RedLight ? new[] { "Tuân thủ", "Vượt đèn" } : new[] { "L0", "L1", "L2", "L3" };

    public static Result Run(TrafficSystem sys, Mode mode, int generations, float minutes, int baseSeed, Func<int, bool> progress = null)
    {
        var r = new Result { mode = mode, names = Names(mode) };
        int n = r.names.Length;
        float[] x = mode == Mode.RedLight ? new[] { 1f - sys.violShare, sys.violShare } : sys.LevelWeights();
        var keepShares = sys.levelShares;
        float keepViol = sys.violShare;
        bool keepRed = sys.redLightOn;
        try
        {
            for (int gen = 0; gen < generations; gen++)
            {
                if (progress != null && !progress(gen)) break;
                if (mode == Mode.RedLight) { sys.violShare = x[1]; sys.redLightOn = true; }
                else sys.levelShares = (float[])x.Clone();
                sys.gameOn = true;
                sys.seed = baseSeed + gen;
                sys.Restart();
                sys.Simulate(minutes * 60f);
                var c = Costs(sys, mode, out int[] samples);
                r.shares.Add((float[])x.Clone());
                r.costs.Add(c);
                r.samples.Add(samples);
                x = Step(x, c, samples, sys.egtEta, sys.egtMutation);
            }
            r.shares.Add(x);                                       // after the last generation
        }
        finally
        {
            sys.levelShares = keepShares;
            sys.violShare = keepViol;
            sys.redLightOn = keepRed;
        }
        return r;
    }

    /// Cost in seconds per approach of each strategy in the generation just simulated (NaN = no sample).
    public static float[] Costs(TrafficSystem sys, Mode mode, out int[] samples)
    {
        var g = sys.gameStats;
        if (mode == Mode.RedLight)
        {
            var c = new float[2];
            samples = new int[2];
            for (int s = 0; s < 2; s++)
            {
                int n = samples[s] = g.sigApproachBy[s];
                if (n == 0) { c[s] = float.NaN; continue; }
                c[s] = (float)(g.redWaitBy[s] / n + sys.egtCatch * sys.egtFine * g.redRunsBy[s] / n
                               + sys.egtNearMiss * (g.emergByStrat[s] + g.petSeriousByStrat[s]) / (double)n);
            }
            return c;
        }
        var cl = new float[TrafficSystem.MaxLevel + 1];
        samples = new int[cl.Length];
        for (int k = 0; k < cl.Length; k++)
        {
            int n = samples[k] = g.approachesBy[k];
            cl[k] = n == 0 ? float.NaN : (g.waitBy[k] + sys.egtNearMiss * (g.emergBy[k] + g.petSeriousBy[k])) / n;
        }
        return cl;
    }

    /// Exponential replicator + mutation; a strategy without a sample keeps the mean cost (no information = no change).
    public static float[] Step(float[] x, float[] cost, int[] samples, float eta, float mutation)
    {
        int n = x.Length;
        double mean = 0, w = 0;
        for (int i = 0; i < n; i++) if (!float.IsNaN(cost[i])) { mean += x[i] * cost[i]; w += x[i]; }
        mean = w > 0 ? mean / w : 0;
        var y = new float[n];
        double tot = 0;
        for (int i = 0; i < n; i++)
        {
            double ci = float.IsNaN(cost[i]) ? mean : cost[i];
            y[i] = (float)(x[i] * Math.Exp(-eta * (ci - mean)));
            tot += y[i];
        }
        for (int i = 0; i < n; i++) y[i] = (float)((1 - mutation) * y[i] / tot + mutation / n);
        return y;
    }

    public static string Csv(Result r)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var sb = new System.Text.StringBuilder("generation");
        var keys = r.mode == Mode.RedLight ? new[] { "comply", "run_red" } : r.names;   // ASCII column names (spreadsheets)
        foreach (var nm in keys) sb.Append(",share_" + nm);
        foreach (var nm in keys) sb.Append(",cost_s_" + nm);
        foreach (var nm in keys) sb.Append(",samples_" + nm);
        sb.Append('\n');
        for (int gen = 0; gen < r.shares.Count; gen++)
        {
            sb.Append(gen);
            foreach (var v in r.shares[gen]) sb.Append(',').Append(v.ToString("F4", inv));
            for (int i = 0; i < r.names.Length; i++)
                sb.Append(',').Append(gen < r.costs.Count && !float.IsNaN(r.costs[gen][i]) ? r.costs[gen][i].ToString("F2", inv) : "");
            for (int i = 0; i < r.names.Length; i++) sb.Append(',').Append(gen < r.samples.Count ? r.samples[gen][i].ToString() : "");
            sb.Append('\n');
        }
        return sb.ToString();
    }
}
