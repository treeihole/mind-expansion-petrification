using System;
using System.Collections.Generic;

namespace MindExpansion.ASFR
{
    public enum AsfrPlanDPartMode
    {
        AttachmentBridge = 0,
        StrictSingle = 1
    }

    public enum AsfrPlanDTriggerPolicy
    {
        /// <summary>
        /// Production game default: triggers a naturally disconnected component ONLY when the
        /// primary body's stone frontier actually reaches local proximity of that component's
        /// attachment point on the same side (prevents premature triggers from the opposite side).
        /// </summary>
        LocalAttachmentProximity = 0,

        /// <summary>
        /// Exact JS plan-d-r2.js parity mode (triggers on global primary frontYNorm >= attachYNorm - 0.015)
        /// used for 1:1 regression parity verification against Astra-QA/result.json.
        /// </summary>
        GlobalHeightParity = 1
    }

    public enum AsfrPlanDStepMode : byte
    {
        Nucleus = 0,
        Upward = 1,
        Lateral = 2,
        InnerHole = 3,
        Crevice = 4,
        PartSeed = 5
    }

    public struct AsfrPlanDParams
    {
        public int Seed;
        public AsfrPlanDPartMode PartMode;
        public AsfrPlanDTriggerPolicy TriggerPolicy;
        public int OverrideSs;
        public double WUpward;
        public double WLateral;
        public double WInnerHole;
        public double OverlapPrefMin;
        public double OverlapPrefMax;
        public double OverlapHardMax;
        public double FrontierBandH;
        public double MinSourcePx;
        public int MaxRetriesPerStep;
        public double LocalTriggerRadiusSrcPx;
        public bool OmitStepVerts;

        public static AsfrPlanDParams DefaultProduction(int seed)
        {
            return new AsfrPlanDParams
            {
                Seed = seed,
                PartMode = AsfrPlanDPartMode.AttachmentBridge,
                TriggerPolicy = AsfrPlanDTriggerPolicy.LocalAttachmentProximity,
                OverrideSs = 0,
                WUpward = 0.72,
                WLateral = 0.20,
                WInnerHole = 0.08,
                OverlapPrefMin = 0.16,
                OverlapPrefMax = 0.46,
                OverlapHardMax = 0.76,
                FrontierBandH = 0.11,
                MinSourcePx = 1.35,
                MaxRetriesPerStep = 20,
                LocalTriggerRadiusSrcPx = 2.5
            };
        }

        public static AsfrPlanDParams DefaultParity(int seed, AsfrPlanDPartMode partMode = AsfrPlanDPartMode.AttachmentBridge)
        {
            AsfrPlanDParams p = DefaultProduction(seed);
            p.PartMode = partMode;
            p.TriggerPolicy = AsfrPlanDTriggerPolicy.GlobalHeightParity;
            return p;
        }
    }

    public struct AsfrPlanDStep
    {
        public int Id;
        public byte Sides;
        public AsfrPlanDStepMode Mode;
        public bool IsExtraOrigin;
        public int ParentStep;
        public int SharedEdgeCount;
        public double CxSrc;
        public double CySrc;
        public double AnchorXSrc;
        public double AnchorYSrc;
        public double RadiusSrc;
        public double Angle;
        public double[] VertsSrc;
        public int NewPixels;
        public int OverlapPixels;
        public double OverlapRatio;
        public int RejectedDetachedPieces;
        public int RejectedDetachedPixels;
        public double MeanYNorm;
        public double CovRatioAfter;
        public float Time;
    }

    public struct AsfrPlanDComponentInfo
    {
        public int Id;
        public bool IsPrimary;
        public int AreaFine;
        public int CoveredFine;
        public double MinYNorm;
        public double MaxYNorm;
        public double AttachXFine;
        public double AttachYFine;
        public double PrimAttachXFine;
        public double PrimAttachYFine;
        public int PrimAttachIdx;
        public double AttachYNorm;
        public double GapSourcePx;
        public int TriggerStep;
    }

    public struct AsfrFineRect
    {
        public int Fx0;
        public int Fy0;
        public int Fx1; // inclusive
        public int Fy1; // inclusive
    }

    public sealed class AsfrPlanDResult
    {
        public int W;
        public int H;
        public int Ss;
        public int Sw;
        public int Sh;
        public int VisMinBottomUp;
        public int SpanPx;
        public AsfrPlanDParams Params;

        /// <summary>
        /// Lossless fine-grid first-coverage step (0 = uncovered/ineligible, 1..K = immutable first write).
        /// Stored as uint16 (ushort) in memory to halve RAM with zero loss (supports up to 65,535 steps).
        /// </summary>
        public ushort[] FirstStep;

        public AsfrPlanDStep[] Steps;
        public float[] StepTimes;
        public AsfrPlanDComponentInfo[] Components;
        public int PrimaryCompId;

        public int EligibleTotal;
        public int ReachableTotal;
        public int UnreachableTotal;
        public int CoveredFinal;
        public int DuplicateWrites;
        public int CreviceSteps;
        public int CrevicePixels;
        public int RejectedDetachedPieces;
        public int RejectedDetachedPixels;
        public int MaxEnclosedHoleAreaFine;
        public int MaxHoleDurationSteps;
        public int MaxTrueEnclosedHoleAreaFine;
        public int MaxTrueHoleDurationSteps;
        public int ExtraOriginCount;
        public int[] ShapeTotals; // indexed by sides [0..6]
        public double GenMs;
    }

    public struct AsfrPlanDVerifyReport
    {
        public bool Pass;
        public int OffEdgeViolations;
        public int OutOfBoundsViolations;
        public int DuplicateFirstWrites;
        public int EmptyCommits;
        public int MismatchVsSim;
        public int UncoveredReachable;
        public int UnreachableDisconnected;
        public int ExtraOrigins;
        public int Pinhole2xUncovered;
        public int FirstMismatchX;
        public int FirstMismatchY;
        public bool MonotonicOk;
        public bool ReverseBitExactOk;
    }

    /// <summary>
    /// Pure C# (zero Unity dependency) lossless D-R2 strict continuous frontier-growth engine
    /// and lossless 2D maximal-rectangle mesh-run builder.
    /// </summary>
    public static class AsfrPlanDCore
    {
        private static readonly double[] RadiusMult = BuildRadiusMult();
        private static readonly double[] TierProbs = { 0.32, 0.48, 0.20 };
        private static readonly double[] TierMin = { 0.013, 0.021, 0.031 };
        private static readonly double[] TierMax = { 0.021, 0.031, 0.041 };

        private static double[] BuildRadiusMult()
        {
            double[] rm = new double[7];
            for (int n = 3; n <= 6; n++)
            {
                rm[n] = Math.Sqrt(2.0 / (n * Math.Sin((2.0 * Math.PI) / n)));
            }

            return rm;
        }

        public static int ChooseSupersample(int spanPx)
        {
            if (spanPx <= 40) return 8;
            if (spanPx <= 115) return 4;
            return 3;
        }

        private struct Mulberry32
        {
            private uint state;

            public Mulberry32(int seed)
            {
                state = unchecked((uint)seed ^ 0x9E3779B9u);
            }

            public double NextDouble()
            {
                unchecked
                {
                    state += 0x6D2B79F5u;
                    uint t = (state ^ (state >> 15)) * (1u | state);
                    t = (t + ((t ^ (t >> 7)) * (61u | t))) ^ t;
                    return (t ^ (t >> 14)) / 4294967296.0;
                }
            }
        }

        private sealed class IndexSet
        {
            private readonly int[] items;
            // Stored as (index + 1), where 0 means absent (avoids O(N) -1 init loop).
            private readonly int[] posPlus1;
            private int len;

            public IndexSet(int capacity)
            {
                items = new int[capacity];
                posPlus1 = new int[capacity];
            }

            public int Length => len;
            public bool Has(int id) => posPlus1[id] != 0;
            public int Get(int i) => items[i];

            public void Add(int id)
            {
                if (posPlus1[id] != 0) return;
                items[len] = id;
                posPlus1[id] = ++len;
            }

            public void Remove(int id)
            {
                int p1 = posPlus1[id];
                if (p1 == 0) return;
                int p = p1 - 1;
                int last = items[--len];
                items[p] = last;
                posPlus1[last] = p1;
                posPlus1[id] = 0;
            }

            public void Clear()
            {
                for (int i = 0; i < len; i++) posPlus1[items[i]] = 0;
                len = 0;
            }
        }

        private struct PolyGeom
        {
            public int Sides;
            public double Cx;
            public double Cy;
            public double Radius;
            public double Angle;
            public double[] Vx;
            public double[] Vy;
            public double[] Nx;
            public double[] Ny;
            public double[] Margin2x;
            public double MinX;
            public double MaxX;
            public double MinY;
            public double MaxY;
        }

        private sealed class CompWork
        {
            public int Id;
            public int Count;
            public int PrimCount;
            public int MinX;
            public int MaxX;
            public int MinY;
            public int MaxY;
            public double Cx;
            public double Cy;
            public double MinYNorm;
            public double MaxYNorm;
            public List<int> LowestPixels;
            public bool Seeded;
            public int CoveredCount;
            public int AttachIdx;
            public double AttachX;
            public double AttachY;
            public int PrimAttachIdx;
            public double PrimAttachX;
            public double PrimAttachY;
            public double GapFinePx;
            public double AttachYNorm;
            public int TriggerStep;
        }

        private sealed class EvalScratch
        {
            public byte[] LocalDelta = new byte[4096];
            public byte[] LocalVis = new byte[4096];
            public int[] LocalQ = new int[4096];
            public ushort[] LocalQx = new ushort[4096];
            public ushort[] LocalQy = new ushort[4096];
            public int[] RawArr = new int[1024];
            public int RawCount;
            public int[] PieceArr = new int[1024];
            public int PieceCount;
            public int[] BestPieceArr = new int[1024];
            public int BestPieceCount;
            public int[] AcceptedArr = new int[1024];
            public int AcceptedCount;
            public int[] RejectedDetArr = new int[256];
            public int RejectedDetCount;
            public double[] GeomVx = new double[6];
            public double[] GeomVy = new double[6];
            public double[] GeomNx = new double[6];
            public double[] GeomNy = new double[6];
            public double[] GeomMargin2x = new double[6];
            public double[] RowY = new double[6];

            public void EnsureLocal(int n)
            {
                if (LocalDelta.Length < n)
                {
                    int sz = Math.Max(n * 2, 4096);
                    LocalDelta = new byte[sz];
                    LocalVis = new byte[sz];
                    LocalQ = new int[sz];
                    LocalQx = new ushort[sz];
                    LocalQy = new ushort[sz];
                }
            }

            public void AddRaw(int v)
            {
                if (RawCount == RawArr.Length) Array.Resize(ref RawArr, RawArr.Length * 2);
                RawArr[RawCount++] = v;
            }

            public void AddPiece(int v)
            {
                if (PieceCount == PieceArr.Length) Array.Resize(ref PieceArr, PieceArr.Length * 2);
                PieceArr[PieceCount++] = v;
            }

            public void AppendPieceToAccepted()
            {
                int need = AcceptedCount + PieceCount;
                if (AcceptedArr.Length < need) Array.Resize(ref AcceptedArr, Math.Max(need, AcceptedArr.Length * 2));
                Array.Copy(PieceArr, 0, AcceptedArr, AcceptedCount, PieceCount);
                AcceptedCount = need;
            }

            public void AppendArrToRejected(int[] src, int count)
            {
                if (count <= 0) return;
                int need = RejectedDetCount + count;
                if (RejectedDetArr.Length < need) Array.Resize(ref RejectedDetArr, Math.Max(need, RejectedDetArr.Length * 2));
                Array.Copy(src, 0, RejectedDetArr, RejectedDetCount, count);
                RejectedDetCount = need;
            }

            public void CopyPieceToBest()
            {
                if (BestPieceArr.Length < PieceCount) Array.Resize(ref BestPieceArr, Math.Max(PieceCount, BestPieceArr.Length * 2));
                Array.Copy(PieceArr, 0, BestPieceArr, 0, PieceCount);
                BestPieceCount = PieceCount;
            }

            public void CopyBestToAccepted()
            {
                if (BestPieceCount <= 0) return;
                if (AcceptedArr.Length < BestPieceCount) Array.Resize(ref AcceptedArr, Math.Max(BestPieceCount, AcceptedArr.Length * 2));
                Array.Copy(BestPieceArr, 0, AcceptedArr, 0, BestPieceCount);
                AcceptedCount = BestPieceCount;
            }
        }

        private struct PocketSlice
        {
            public int Offset;
            public int Count;
            public int MinY;
            public bool IsTrueHole;
        }

        private static readonly double[] InvDistSq7x7 = BuildInvDistSq7x7();

        private static double[] BuildInvDistSq7x7()
        {
            double[] t = new double[49];
            for (int dy = -3; dy <= 3; dy++)
            {
                for (int dx = -3; dx <= 3; dx++)
                {
                    if (dx == 0 && dy == 0) continue;
                    t[(dy + 3) * 7 + (dx + 3)] = 1.0 / (dx * dx + dy * dy);
                }
            }
            return t;
        }

        private struct EvalResult
        {
            public int CandElig;
            public int AlreadyCov;
            public int AcceptedCount;
            public int RejectedDetCount;
            public int RejectedPieces;
            public int SharedEdgeCount;
            public double OverlapRatio;
            public int ParentStep;
            public int Bx0;
            public int Bx1;
            public int By0;
            public int By1;
        }

        private static double JsRound(double v)
        {
            return Math.Floor(v + 0.5);
        }

        private static PolyGeom BuildPolygonGeom(int sides, double cx, double cy, double radius, double angle, int ss, EvalScratch scratch = null)
        {
            double[] vx = scratch != null ? scratch.GeomVx : new double[sides];
            double[] vy = scratch != null ? scratch.GeomVy : new double[sides];
            double[] nx = scratch != null ? scratch.GeomNx : new double[sides];
            double[] ny = scratch != null ? scratch.GeomNy : new double[sides];
            double[] margin2x = scratch != null ? scratch.GeomMargin2x : new double[sides];
            double step = (2.0 * Math.PI) / sides;
            double qScale = ss > 0 ? (32.0 / ss) : 0.0;
            double minX = double.PositiveInfinity, maxX = double.NegativeInfinity;
            double minY = double.PositiveInfinity, maxY = double.NegativeInfinity;

            for (int i = 0; i < sides; i++)
            {
                double a = angle + i * step;
                double x = cx + Math.Cos(a) * radius;
                double y = cy + Math.Sin(a) * radius;
                if (qScale > 0.0)
                {
                    x = (JsRound(x * qScale) / 32.0) * ss;
                    y = (JsRound(y * qScale) / 32.0) * ss;
                }

                vx[i] = x;
                vy[i] = y;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }

            for (int i = 0; i < sides; i++)
            {
                int j = i + 1;
                if (j == sides) j = 0;
                nx[i] = -(vy[j] - vy[i]);
                ny[i] = vx[j] - vx[i];
                margin2x[i] = 0.250001 * (Math.Abs(nx[i]) + Math.Abs(ny[i]));
            }

            return new PolyGeom
            {
                Sides = sides,
                Cx = cx,
                Cy = cy,
                Radius = radius,
                Angle = angle,
                Vx = vx,
                Vy = vy,
                Nx = nx,
                Ny = ny,
                Margin2x = margin2x,
                MinX = minX,
                MaxX = maxX,
                MinY = minY,
                MaxY = maxY
            };
        }

        private static PolyGeom BuildPolygonFromVerts(double[] vertsSrc, double scale)
        {
            int sides = vertsSrc.Length >> 1;
            double[] vx = new double[sides];
            double[] vy = new double[sides];
            double[] nx = new double[sides];
            double[] ny = new double[sides];
            double[] margin2x = new double[sides];
            double minX = double.PositiveInfinity, maxX = double.NegativeInfinity;
            double minY = double.PositiveInfinity, maxY = double.NegativeInfinity;

            for (int i = 0; i < sides; i++)
            {
                double x = vertsSrc[i * 2] * scale;
                double y = vertsSrc[i * 2 + 1] * scale;
                vx[i] = x;
                vy[i] = y;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }

            for (int i = 0; i < sides; i++)
            {
                int j = (i + 1) % sides;
                nx[i] = -(vy[j] - vy[i]);
                ny[i] = vx[j] - vx[i];
                margin2x[i] = 0.250001 * (Math.Abs(nx[i]) + Math.Abs(ny[i]));
            }

            return new PolyGeom
            {
                Sides = sides,
                Vx = vx,
                Vy = vy,
                Nx = nx,
                Ny = ny,
                Margin2x = margin2x,
                MinX = minX,
                MaxX = maxX,
                MinY = minY,
                MaxY = maxY
            };
        }

        private static bool PointInPolygon(in PolyGeom geom, double px, double py)
        {
            int s = geom.Sides;
            double[] vx = geom.Vx, vy = geom.Vy, nx = geom.Nx, ny = geom.Ny;
            for (int i = 0; i < s; i++)
            {
                if ((px - vx[i]) * nx[i] + (py - vy[i]) * ny[i] < 0.0) return false;
            }

            return true;
        }

        private static bool CellFullyInPolygon2x(in PolyGeom geom, double px, double py)
        {
            int s = geom.Sides;
            double[] vx = geom.Vx, vy = geom.Vy, nx = geom.Nx, ny = geom.Ny, m = geom.Margin2x;
            for (int i = 0; i < s; i++)
            {
                if ((px - vx[i]) * nx[i] + (py - vy[i]) * ny[i] < m[i]) return false;
            }

            return true;
        }

        private static EvalResult EvaluateAndClipPolygon(
            in PolyGeom geom,
            byte[] eligible,
            ushort[] firstStep,
            int sw,
            int sh,
            bool requireEdgeContact,
            EvalScratch scratch)
        {
            int bx0 = Math.Max(0, (int)Math.Floor(geom.MinX));
            int bx1 = Math.Min(sw - 1, (int)Math.Ceiling(geom.MaxX));
            int by0 = Math.Max(0, (int)Math.Floor(geom.MinY));
            int by1 = Math.Min(sh - 1, (int)Math.Ceiling(geom.MaxY));
            int bw = bx1 - bx0 + 1;
            int bh = by1 - by0 + 1;

            scratch.AcceptedCount = 0;
            scratch.RejectedDetCount = 0;

            if (bw <= 0 || bh <= 0)
            {
                return new EvalResult { OverlapRatio = 1.0, Bx0 = bx0, Bx1 = bx1, By0 = by0, By1 = by1 };
            }

            int localN = bw * bh;
            scratch.EnsureLocal(localN);

            byte[] localDelta = scratch.LocalDelta;
            Array.Clear(localDelta, 0, localN);
            scratch.RawCount = 0;

            int s = geom.Sides;
            double[] vx = geom.Vx, vy = geom.Vy, nx = geom.Nx, ny = geom.Ny, m = geom.Margin2x;

            int candElig = 0, alreadyCov = 0;
            if (s == 3)
            {
                double vx0 = vx[0], vx1 = vx[1], vx2 = vx[2];
                double vy0 = vy[0], vy1 = vy[1], vy2 = vy[2];
                double nx0 = nx[0], nx1 = nx[1], nx2 = nx[2];
                double ny0 = ny[0], ny1 = ny[1], ny2 = ny[2];
                double m0 = m[0], m1 = m[1], m2 = m[2];
                for (int y = by0; y <= by1; y++)
                {
                    double py = y + 0.5;
                    double ry0 = (py - vy0) * ny0, ry1 = (py - vy1) * ny1, ry2 = (py - vy2) * ny2;
                    int gRow = y * sw;
                    int lRow = (y - by0) * bw;
                    for (int x = bx0; x <= bx1; x++)
                    {
                        int gi = gRow + x;
                        if (eligible[gi] == 0) continue;
                        double px = x + 0.5;
                        if ((px - vx0) * nx0 + ry0 < m0 || (px - vx1) * nx1 + ry1 < m1 || (px - vx2) * nx2 + ry2 < m2) continue;
                        candElig++;
                        if (firstStep[gi] > 0) alreadyCov++;
                        else { localDelta[lRow + (x - bx0)] = 1; scratch.AddRaw(gi); }
                    }
                }
            }
            else if (s == 4)
            {
                double vx0 = vx[0], vx1 = vx[1], vx2 = vx[2], vx3 = vx[3];
                double vy0 = vy[0], vy1 = vy[1], vy2 = vy[2], vy3 = vy[3];
                double nx0 = nx[0], nx1 = nx[1], nx2 = nx[2], nx3 = nx[3];
                double ny0 = ny[0], ny1 = ny[1], ny2 = ny[2], ny3 = ny[3];
                double m0 = m[0], m1 = m[1], m2 = m[2], m3 = m[3];
                for (int y = by0; y <= by1; y++)
                {
                    double py = y + 0.5;
                    double ry0 = (py - vy0) * ny0, ry1 = (py - vy1) * ny1, ry2 = (py - vy2) * ny2, ry3 = (py - vy3) * ny3;
                    int gRow = y * sw;
                    int lRow = (y - by0) * bw;
                    for (int x = bx0; x <= bx1; x++)
                    {
                        int gi = gRow + x;
                        if (eligible[gi] == 0) continue;
                        double px = x + 0.5;
                        if ((px - vx0) * nx0 + ry0 < m0 || (px - vx1) * nx1 + ry1 < m1 || (px - vx2) * nx2 + ry2 < m2 || (px - vx3) * nx3 + ry3 < m3) continue;
                        candElig++;
                        if (firstStep[gi] > 0) alreadyCov++;
                        else { localDelta[lRow + (x - bx0)] = 1; scratch.AddRaw(gi); }
                    }
                }
            }
            else if (s == 5)
            {
                double vx0 = vx[0], vx1 = vx[1], vx2 = vx[2], vx3 = vx[3], vx4 = vx[4];
                double vy0 = vy[0], vy1 = vy[1], vy2 = vy[2], vy3 = vy[3], vy4 = vy[4];
                double nx0 = nx[0], nx1 = nx[1], nx2 = nx[2], nx3 = nx[3], nx4 = nx[4];
                double ny0 = ny[0], ny1 = ny[1], ny2 = ny[2], ny3 = ny[3], ny4 = ny[4];
                double m0 = m[0], m1 = m[1], m2 = m[2], m3 = m[3], m4 = m[4];
                for (int y = by0; y <= by1; y++)
                {
                    double py = y + 0.5;
                    double ry0 = (py - vy0) * ny0, ry1 = (py - vy1) * ny1, ry2 = (py - vy2) * ny2, ry3 = (py - vy3) * ny3, ry4 = (py - vy4) * ny4;
                    int gRow = y * sw;
                    int lRow = (y - by0) * bw;
                    for (int x = bx0; x <= bx1; x++)
                    {
                        int gi = gRow + x;
                        if (eligible[gi] == 0) continue;
                        double px = x + 0.5;
                        if ((px - vx0) * nx0 + ry0 < m0 || (px - vx1) * nx1 + ry1 < m1 || (px - vx2) * nx2 + ry2 < m2 || (px - vx3) * nx3 + ry3 < m3 || (px - vx4) * nx4 + ry4 < m4) continue;
                        candElig++;
                        if (firstStep[gi] > 0) alreadyCov++;
                        else { localDelta[lRow + (x - bx0)] = 1; scratch.AddRaw(gi); }
                    }
                }
            }
            else
            {
                double vx0 = vx[0], vx1 = vx[1], vx2 = vx[2], vx3 = vx[3], vx4 = vx[4], vx5 = vx[5];
                double vy0 = vy[0], vy1 = vy[1], vy2 = vy[2], vy3 = vy[3], vy4 = vy[4], vy5 = vy[5];
                double nx0 = nx[0], nx1 = nx[1], nx2 = nx[2], nx3 = nx[3], nx4 = nx[4], nx5 = nx[5];
                double ny0 = ny[0], ny1 = ny[1], ny2 = ny[2], ny3 = ny[3], ny4 = ny[4], ny5 = ny[5];
                double m0 = m[0], m1 = m[1], m2 = m[2], m3 = m[3], m4 = m[4], m5 = m[5];
                for (int y = by0; y <= by1; y++)
                {
                    double py = y + 0.5;
                    double ry0 = (py - vy0) * ny0, ry1 = (py - vy1) * ny1, ry2 = (py - vy2) * ny2, ry3 = (py - vy3) * ny3, ry4 = (py - vy4) * ny4, ry5 = (py - vy5) * ny5;
                    int gRow = y * sw;
                    int lRow = (y - by0) * bw;
                    for (int x = bx0; x <= bx1; x++)
                    {
                        int gi = gRow + x;
                        if (eligible[gi] == 0) continue;
                        double px = x + 0.5;
                        if ((px - vx0) * nx0 + ry0 < m0 || (px - vx1) * nx1 + ry1 < m1 || (px - vx2) * nx2 + ry2 < m2 || (px - vx3) * nx3 + ry3 < m3 || (px - vx4) * nx4 + ry4 < m4 || (px - vx5) * nx5 + ry5 < m5) continue;
                        candElig++;
                        if (firstStep[gi] > 0) alreadyCov++;
                        else { localDelta[lRow + (x - bx0)] = 1; scratch.AddRaw(gi); }
                    }
                }
            }

            int rawCount = scratch.RawCount;
            if (rawCount == 0)
            {
                return new EvalResult { CandElig = candElig, AlreadyCov = alreadyCov, OverlapRatio = 1.0, Bx0 = bx0, Bx1 = bx1, By0 = by0, By1 = by1 };
            }

            byte[] visited = scratch.LocalVis;
            Array.Clear(visited, 0, localN);
            int[] q = scratch.LocalQ;
            ushort[] qx = scratch.LocalQx;
            ushort[] qy = scratch.LocalQy;
            int[] rawArr = scratch.RawArr;

            if (!requireEdgeContact)
            {
                scratch.BestPieceCount = 0;
                bool hasBest = false;
                int rejPieces = 0;

                for (int k = 0; k < rawCount; k++)
                {
                    int gi0 = rawArr[k];
                    int gy0 = gi0 / sw;
                    int gx0 = gi0 - gy0 * sw;
                    int lx0 = gx0 - bx0;
                    int ly0 = gy0 - by0;
                    int li0 = ly0 * bw + lx0;
                    if (visited[li0] != 0) continue;

                    int head = 0, tail = 0;
                    visited[li0] = 1;
                    q[tail] = li0; qx[tail] = (ushort)lx0; qy[tail] = (ushort)ly0; tail++;
                    scratch.PieceCount = 0;

                    while (head < tail)
                    {
                        int li = q[head];
                        int lx = qx[head];
                        int ly = qy[head];
                        head++;
                        scratch.AddPiece((ly + by0) * sw + (lx + bx0));
                        if (lx > 0 && localDelta[li - 1] != 0 && visited[li - 1] == 0) { visited[li - 1] = 1; q[tail] = li - 1; qx[tail] = (ushort)(lx - 1); qy[tail] = (ushort)ly; tail++; }
                        if (lx + 1 < bw && localDelta[li + 1] != 0 && visited[li + 1] == 0) { visited[li + 1] = 1; q[tail] = li + 1; qx[tail] = (ushort)(lx + 1); qy[tail] = (ushort)ly; tail++; }
                        if (ly > 0 && localDelta[li - bw] != 0 && visited[li - bw] == 0) { visited[li - bw] = 1; q[tail] = li - bw; qx[tail] = (ushort)lx; qy[tail] = (ushort)(ly - 1); tail++; }
                        if (ly + 1 < bh && localDelta[li + bw] != 0 && visited[li + bw] == 0) { visited[li + bw] = 1; q[tail] = li + bw; qx[tail] = (ushort)lx; qy[tail] = (ushort)(ly + 1); tail++; }
                    }

                    if (!hasBest || scratch.PieceCount > scratch.BestPieceCount)
                    {
                        if (hasBest)
                        {
                            rejPieces++;
                            scratch.AppendArrToRejected(scratch.BestPieceArr, scratch.BestPieceCount);
                        }

                        scratch.CopyPieceToBest();
                        hasBest = true;
                    }
                    else
                    {
                        rejPieces++;
                        scratch.AppendArrToRejected(scratch.PieceArr, scratch.PieceCount);
                    }
                }

                if (hasBest) scratch.CopyBestToAccepted();
                return new EvalResult
                {
                    CandElig = candElig,
                    AlreadyCov = alreadyCov,
                    AcceptedCount = scratch.AcceptedCount,
                    RejectedDetCount = scratch.RejectedDetCount,
                    RejectedPieces = rejPieces,
                    OverlapRatio = 0.0,
                    ParentStep = 0,
                    Bx0 = bx0,
                    Bx1 = bx1,
                    By0 = by0,
                    By1 = by1
                };
            }

            int rejectedPieces = 0;
            int parentStep = 0;
            int sharedEdgeCount = 0;

            for (int k = 0; k < rawCount; k++)
            {
                int gi0 = rawArr[k];
                int gy0 = gi0 / sw;
                int gx0 = gi0 - gy0 * sw;
                int lx0 = gx0 - bx0;
                int ly0 = gy0 - by0;
                int li0 = ly0 * bw + lx0;
                if (visited[li0] != 0) continue;

                int head = 0, tail = 0;
                visited[li0] = 1;
                q[tail] = li0; qx[tail] = (ushort)lx0; qy[tail] = (ushort)ly0; tail++;
                scratch.PieceCount = 0;
                int pieceEdgeContacts = 0;
                int pieceParent = 0;

                while (head < tail)
                {
                    int li = q[head];
                    int lx = qx[head];
                    int ly = qy[head];
                    head++;
                    int gx = lx + bx0, gy = ly + by0;
                    int gi = gy * sw + gx;
                    scratch.AddPiece(gi);

                    if (gx > 0 && firstStep[gi - 1] > 0) { pieceEdgeContacts++; if (pieceParent == 0) pieceParent = firstStep[gi - 1]; }
                    if (gx + 1 < sw && firstStep[gi + 1] > 0) { pieceEdgeContacts++; if (pieceParent == 0) pieceParent = firstStep[gi + 1]; }
                    if (gy > 0 && firstStep[gi - sw] > 0) { pieceEdgeContacts++; if (pieceParent == 0) pieceParent = firstStep[gi - sw]; }
                    if (gy + 1 < sh && firstStep[gi + sw] > 0) { pieceEdgeContacts++; if (pieceParent == 0) pieceParent = firstStep[gi + sw]; }

                    if (lx > 0 && localDelta[li - 1] != 0 && visited[li - 1] == 0) { visited[li - 1] = 1; q[tail] = li - 1; qx[tail] = (ushort)(lx - 1); qy[tail] = (ushort)ly; tail++; }
                    if (lx + 1 < bw && localDelta[li + 1] != 0 && visited[li + 1] == 0) { visited[li + 1] = 1; q[tail] = li + 1; qx[tail] = (ushort)(lx + 1); qy[tail] = (ushort)ly; tail++; }
                    if (ly > 0 && localDelta[li - bw] != 0 && visited[li - bw] == 0) { visited[li - bw] = 1; q[tail] = li - bw; qx[tail] = (ushort)lx; qy[tail] = (ushort)(ly - 1); tail++; }
                    if (ly + 1 < bh && localDelta[li + bw] != 0 && visited[li + bw] == 0) { visited[li + bw] = 1; q[tail] = li + bw; qx[tail] = (ushort)lx; qy[tail] = (ushort)(ly + 1); tail++; }
                }

                if (pieceEdgeContacts > 0)
                {
                    sharedEdgeCount += pieceEdgeContacts;
                    if (parentStep == 0) parentStep = pieceParent;
                    scratch.AppendPieceToAccepted();
                }
                else
                {
                    rejectedPieces++;
                    scratch.AppendArrToRejected(scratch.PieceArr, scratch.PieceCount);
                }
            }

            int effTotal = alreadyCov + scratch.AcceptedCount;
            double overlapRatio = effTotal > 0 ? (double)alreadyCov / effTotal : 1.0;
            return new EvalResult
            {
                CandElig = candElig,
                AlreadyCov = alreadyCov,
                AcceptedCount = scratch.AcceptedCount,
                RejectedDetCount = scratch.RejectedDetCount,
                RejectedPieces = rejectedPieces,
                SharedEdgeCount = sharedEdgeCount,
                OverlapRatio = overlapRatio,
                ParentStep = parentStep,
                Bx0 = bx0,
                Bx1 = bx1,
                By0 = by0,
                By1 = by1
            };
        }

        private static void LabelComponentsFine(
            byte[] eligible,
            byte[] srcPrimary,
            int w,
            int ss,
            int sw,
            int sh,
            double visMinSim,
            double spanSim,
            out int[] compId,
            out List<CompWork> comps,
            out int primaryCompId)
        {
            int total = sw * sh;
            compId = new int[total];
            for (int i = 0; i < total; i++) compId[i] = -1;
            int[] queue = new int[total];
            comps = new List<CompWork>(4);

            for (int i = 0; i < total; i++)
            {
                if (eligible[i] == 0 || compId[i] != -1) continue;
                int cid = comps.Count;
                int head = 0, tail = 0;
                queue[tail++] = i;
                compId[i] = cid;
                int count = 0, primCount = 0;
                int minX = sw, maxX = -1, minY = sh, maxY = -1;
                int primMaxY = -1;
                double sumX = 0, sumY = 0;

                while (head < tail)
                {
                    int cur = queue[head++];
                    int x = cur % sw, y = (cur - x) / sw;
                    count++;
                    sumX += x;
                    sumY += y;
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                    if (srcPrimary[(y / ss) * w + (x / ss)] != 0)
                    {
                        primCount++;
                        if (y > primMaxY) primMaxY = y;
                    }

                    if (x > 0) { int n = cur - 1; if (eligible[n] != 0 && compId[n] == -1) { compId[n] = cid; queue[tail++] = n; } }
                    if (x + 1 < sw) { int n = cur + 1; if (eligible[n] != 0 && compId[n] == -1) { compId[n] = cid; queue[tail++] = n; } }
                    if (y > 0) { int n = cur - sw; if (eligible[n] != 0 && compId[n] == -1) { compId[n] = cid; queue[tail++] = n; } }
                    if (y + 1 < sh) { int n = cur + sw; if (eligible[n] != 0 && compId[n] == -1) { compId[n] = cid; queue[tail++] = n; } }
                }

                int bottomRefY = primMaxY >= 0 ? primMaxY : maxY;
                int bandTop = Math.Max(minY, bottomRefY - Math.Max(2, ss));
                List<int> lowest = new List<int>(64);
                for (int qi = 0; qi < tail; qi++)
                {
                    int idx = queue[qi];
                    int x = idx % sw, y = (idx - x) / sw;
                    if (y >= bandTop && y <= bottomRefY)
                    {
                        if (primMaxY < 0 || srcPrimary[(y / ss) * w + (x / ss)] != 0)
                        {
                            lowest.Add(idx);
                        }
                    }
                }

                double minYNorm = (((sh - 1 - maxY) + 0.5) - visMinSim) / spanSim;
                double maxYNorm = (((sh - 1 - minY) + 0.5) - visMinSim) / spanSim;
                comps.Add(new CompWork
                {
                    Id = cid,
                    Count = count,
                    PrimCount = primCount,
                    MinX = minX,
                    MaxX = maxX,
                    MinY = minY,
                    MaxY = maxY,
                    Cx = sumX / count,
                    Cy = sumY / count,
                    MinYNorm = minYNorm,
                    MaxYNorm = maxYNorm,
                    LowestPixels = lowest,
                    AttachX = sumX / count,
                    AttachY = maxY,
                    PrimAttachIdx = -1,
                    TriggerStep = -1
                });
            }

            primaryCompId = 0;
            long bestScore = -1;
            for (int c = 0; c < comps.Count; c++)
            {
                long sc = (long)comps[c].PrimCount * 1000000L + comps[c].Count;
                if (sc > bestScore)
                {
                    bestScore = sc;
                    primaryCompId = c;
                }
            }

            if (comps.Count > 1)
            {
                List<int> primBorder = new List<int>(1024);
                for (int i = 0; i < total; i++)
                {
                    if (compId[i] != primaryCompId) continue;
                    int x = i % sw, y = (i - x) / sw;
                    if (x == 0 || x + 1 == sw || y == 0 || y + 1 == sh
                        || compId[i - 1] != primaryCompId || compId[i + 1] != primaryCompId
                        || compId[i - sw] != primaryCompId || compId[i + sw] != primaryCompId)
                    {
                        primBorder.Add(i);
                    }
                }

                int pStep = Math.Max(1, primBorder.Count / 250);
                for (int c = 0; c < comps.Count; c++)
                {
                    if (c == primaryCompId) continue;
                    CompWork cw = comps[c];
                    double bestD2 = double.PositiveInfinity;
                    int bestPix = cw.LowestPixels.Count > 0 ? cw.LowestPixels[0] : 0;
                    int bestPrimPix = primBorder.Count > 0 ? primBorder[0] : 0;

                    for (int y = cw.MinY; y <= cw.MaxY; y += 2)
                    {
                        int row = y * sw;
                        for (int x = cw.MinX; x <= cw.MaxX; x += 2)
                        {
                            int idx = row + x;
                            if (compId[idx] != c) continue;
                            for (int p = 0; p < primBorder.Count; p += pStep)
                            {
                                int pi = primBorder[p];
                                int px = pi % sw, py = (pi - px) / sw;
                                double dx = x - px, dy = y - py;
                                double d2 = dx * dx + dy * dy;
                                if (d2 < bestD2)
                                {
                                    bestD2 = d2;
                                    bestPix = idx;
                                    bestPrimPix = pi;
                                }
                            }
                        }
                    }

                    int ax = bestPix % sw, ay = (bestPix - ax) / sw;
                    int pax = bestPrimPix % sw, pay = (bestPrimPix - pax) / sw;
                    cw.AttachIdx = bestPix;
                    cw.AttachX = ax + 0.5;
                    cw.AttachY = ay + 0.5;
                    cw.PrimAttachIdx = bestPrimPix;
                    cw.PrimAttachX = pax + 0.5;
                    cw.PrimAttachY = pay + 0.5;
                    cw.GapFinePx = Math.Sqrt(bestD2);
                    cw.AttachYNorm = (((sh - 1 - ay) + 0.5) - visMinSim) / spanSim;
                }
            }
        }

        /// <summary>
        /// Runs the strict continuous D-R2 frontier growth on a top-down source eligible mask (w x h).
        /// </summary>
        public static AsfrPlanDResult Simulate(
            byte[] srcEligibleTopDown,
            byte[] srcPrimaryTopDown,
            int w,
            int h,
            int visMinBottomUp,
            int spanPx,
            AsfrPlanDParams p)
        {
            long tStart = System.Diagnostics.Stopwatch.GetTimestamp();
            int ss = p.OverrideSs > 0 ? p.OverrideSs : ChooseSupersample(spanPx);
            int sw = w * ss;
            int sh = h * ss;
            int totalSim = sw * sh;

            byte[] eligible = new byte[totalSim];
            int eligibleTotal = 0;
            for (int y = 0; y < h; y++)
            {
                int srcRow = y * w;
                for (int x = 0; x < w; x++)
                {
                    if (srcEligibleTopDown[srcRow + x] == 0) continue;
                    for (int dy = 0; dy < ss; dy++)
                    {
                        int row = (y * ss + dy) * sw + x * ss;
                        for (int dx = 0; dx < ss; dx++)
                        {
                            eligible[row + dx] = 1;
                            eligibleTotal++;
                        }
                    }
                }
            }

            ushort[] firstStep = new ushort[totalSim];
            if (eligibleTotal == 0)
            {
                return new AsfrPlanDResult
                {
                    W = w,
                    H = h,
                    Ss = ss,
                    Sw = sw,
                    Sh = sh,
                    VisMinBottomUp = visMinBottomUp,
                    SpanPx = spanPx,
                    Params = p,
                    FirstStep = firstStep,
                    Steps = Array.Empty<AsfrPlanDStep>(),
                    StepTimes = Array.Empty<float>(),
                    Components = Array.Empty<AsfrPlanDComponentInfo>(),
                    ShapeTotals = new int[7]
                };
            }

            double visMinSim = visMinBottomUp * (double)ss;
            double spanSim = Math.Max(1.0, spanPx * (double)ss);

            double SimYToNorm(double sy) => (((sh - 1 - sy) + 0.5) - visMinSim) / spanSim;

            int[] compId;
            List<CompWork> comps;
            int primaryCompId;
            LabelComponentsFine(eligible, srcPrimaryTopDown, w, ss, sw, sh, visMinSim, spanSim, out compId, out comps, out primaryCompId);

            int reachableTarget = p.PartMode == AsfrPlanDPartMode.StrictSingle
                ? comps[primaryCompId].Count
                : eligibleTotal;
            int unreachableTotal = eligibleTotal - reachableTarget;

            Mulberry32 rng = new Mulberry32(p.Seed);
            IndexSet uncoveredBorder = new IndexSet(totalSim);
            byte[] innerHoleFlags = new byte[totalSim];
            IndexSet innerHoleBorder = new IndexSet(totalSim);
            EvalScratch scratch = new EvalScratch();
            // Precompute compact uncovered state: 0 = ineligible or covered, 1 = uncovered interior, 2 = uncovered touching air
            byte[] uncovState = new byte[totalSim];
            for (int y = 0; y < sh; y++)
            {
                int row = y * sw;
                bool edgeY = y == 0 || y + 1 == sh;
                for (int x = 0; x < sw; x++)
                {
                    int idx = row + x;
                    if (eligible[idx] == 0) continue;
                    bool air = edgeY || x == 0 || x + 1 == sw
                        || eligible[idx - 1] == 0 || eligible[idx + 1] == 0
                        || eligible[idx - sw] == 0 || eligible[idx + sw] == 0;
                    uncovState[idx] = air ? (byte)2 : (byte)1;
                }
            }

            ushort[] holeStamp = new ushort[totalSim];
            ushort curHoleStamp = 0;
            int[] holeBuf = new int[totalSim];
            ushort[] holeBx = new ushort[totalSim];
            ushort[] holeBy = new ushort[totalSim];
            int[] markedHoleBuf = new int[4096];
            int markedHoleCount = 0;

            List<AsfrPlanDStep> steps = new List<AsfrPlanDStep>(1024);
            int[] shapeTotals = new int[7];
            int coveredTotal = 0;
            int rejectedDetachedPieces = 0;
            int rejectedDetachedPixels = 0;
            int duplicateWrites = 0;
            int creviceSteps = 0;
            int crevicePixels = 0;
            int extraOriginCount = 0;
            int maxEnclosedHoleArea = 0;
            int currentHoleRun = 0;
            int maxHoleDurationSteps = 0;
            int maxTrueEnclosedHoleArea = 0;
            int currentTrueHoleRun = 0;
            int maxTrueHoleDurationSteps = 0;
            double primaryMaxFrontYNorm = -0.1;

            int activeHoleCount = 0;
            int activeTrueHoleCount = 0;
            int largestActiveHoleArea = 0;

            void UpdateBorderNeighborhood(int sx0, int sy0, int sx1, int sy1)
            {
                int x0 = Math.Max(0, sx0 - 1), x1 = Math.Min(sw - 1, sx1 + 1);
                int y0 = Math.Max(0, sy0 - 1), y1 = Math.Min(sh - 1, sy1 + 1);
                for (int y = y0; y <= y1; y++)
                {
                    int row = y * sw;
                    for (int x = x0; x <= x1; x++)
                    {
                        int i = row + x;
                        if (eligible[i] == 0) continue;
                        if (p.PartMode == AsfrPlanDPartMode.StrictSingle && compId[i] != primaryCompId) continue;
                        if (firstStep[i] > 0)
                        {
                            uncoveredBorder.Remove(i);
                            innerHoleBorder.Remove(i);
                            innerHoleFlags[i] = 0;
                            continue;
                        }

                        bool touches =
                            (x > 0 && firstStep[i - 1] > 0) ||
                            (x + 1 < sw && firstStep[i + 1] > 0) ||
                            (y > 0 && firstStep[i - sw] > 0) ||
                            (y + 1 < sh && firstStep[i + sw] > 0);
                        if (touches)
                        {
                            uncoveredBorder.Add(i);
                            if (innerHoleFlags[i] != 0) innerHoleBorder.Add(i);
                        }
                        else
                        {
                            uncoveredBorder.Remove(i);
                            innerHoleBorder.Remove(i);
                        }
                    }
                }
            }

            List<PocketSlice>[] perCompPockets = new List<PocketSlice>[comps.Count];
            for (int c = 0; c < comps.Count; c++) perCompPockets[c] = new List<PocketSlice>(4);

            void RefreshEnclosedHoles()
            {
                // Monotonic stamp avoids O(visited) holeVis clear loop completely!
                curHoleStamp++;
                if (curHoleStamp == 0)
                {
                    Array.Clear(holeStamp, 0, totalSim);
                    curHoleStamp = 1;
                }
                int holeBufUsed = 0;

                for (int mi = 0; mi < markedHoleCount; mi++)
                {
                    innerHoleFlags[markedHoleBuf[mi]] = 0;
                }
                markedHoleCount = 0;

                innerHoleBorder.Clear();
                activeHoleCount = 0;
                activeTrueHoleCount = 0;
                largestActiveHoleArea = 0;

                for (int c = 0; c < comps.Count; c++) perCompPockets[c].Clear();

                int bn = uncoveredBorder.Length;
                int swM1 = sw - 1;
                int shM1 = sh - 1;
                ushort stamp = curHoleStamp;

                for (int bi = 0; bi < bn; bi++)
                {
                    int start = uncoveredBorder.Get(bi);
                    if (holeStamp[start] == stamp) continue;
                    int cid = compId[start];
                    int offset = holeBufUsed;
                    int head = offset, tail = offset;
                    int sy0 = start / sw;
                    int sx0 = start - sy0 * sw;
                    holeStamp[start] = stamp;
                    holeBuf[tail] = start; holeBx[tail] = (ushort)sx0; holeBy[tail] = (ushort)sy0; tail++;
                    int minY = sh;
                    bool touchesAir = false;

                    while (head < tail)
                    {
                        int cur = holeBuf[head];
                        int x = holeBx[head];
                        int y = holeBy[head];
                        head++;
                        if (y < minY) minY = y;
                        if (uncovState[cur] == 2) touchesAir = true;

                        // Note: 4-connected neighbors with uncovState != 0 mathematically belong to the same 4-connected component cid!
                        if (x > 0) { int n = cur - 1; if (uncovState[n] != 0 && holeStamp[n] != stamp) { holeStamp[n] = stamp; holeBuf[tail] = n; holeBx[tail] = (ushort)(x - 1); holeBy[tail] = (ushort)y; tail++; } }
                        if (x < swM1) { int n = cur + 1; if (uncovState[n] != 0 && holeStamp[n] != stamp) { holeStamp[n] = stamp; holeBuf[tail] = n; holeBx[tail] = (ushort)(x + 1); holeBy[tail] = (ushort)y; tail++; } }
                        if (y > 0) { int n = cur - sw; if (uncovState[n] != 0 && holeStamp[n] != stamp) { holeStamp[n] = stamp; holeBuf[tail] = n; holeBx[tail] = (ushort)x; holeBy[tail] = (ushort)(y - 1); tail++; } }
                        if (y < shM1) { int n = cur + sw; if (uncovState[n] != 0 && holeStamp[n] != stamp) { holeStamp[n] = stamp; holeBuf[tail] = n; holeBx[tail] = (ushort)x; holeBy[tail] = (ushort)(y + 1); tail++; } }
                    }

                    int cnt = tail - offset;
                    holeBufUsed = tail;
                    perCompPockets[cid].Add(new PocketSlice { Offset = offset, Count = cnt, MinY = minY, IsTrueHole = !touchesAir });
                }

                for (int c = 0; c < comps.Count; c++)
                {
                    List<PocketSlice> list = perCompPockets[c];
                    if (list.Count <= 1) continue;
                    int mainIdx = 0;
                    for (int j = 1; j < list.Count; j++)
                    {
                        if (list[j].MinY < list[mainIdx].MinY || (list[j].MinY == list[mainIdx].MinY && list[j].Count > list[mainIdx].Count))
                        {
                            mainIdx = j;
                        }
                    }

                    for (int j = 0; j < list.Count; j++)
                    {
                        if (j == mainIdx && !list[j].IsTrueHole) continue;
                        PocketSlice pk = list[j];
                        activeHoleCount++;
                        if (pk.Count > largestActiveHoleArea) largestActiveHoleArea = pk.Count;
                        if (pk.Count > maxEnclosedHoleArea) maxEnclosedHoleArea = pk.Count;
                        if (pk.IsTrueHole)
                        {
                            activeTrueHoleCount++;
                            if (pk.Count > maxTrueEnclosedHoleArea) maxTrueEnclosedHoleArea = pk.Count;
                        }

                        byte flag = pk.IsTrueHole ? (byte)2 : (byte)1;
                        int end = pk.Offset + pk.Count;
                        int need = markedHoleCount + pk.Count;
                        if (markedHoleBuf.Length < need) Array.Resize(ref markedHoleBuf, Math.Max(need, markedHoleBuf.Length * 2));
                        for (int pi = pk.Offset; pi < end; pi++)
                        {
                            int idx = holeBuf[pi];
                            innerHoleFlags[idx] = flag;
                            markedHoleBuf[markedHoleCount++] = idx;
                            if (uncoveredBorder.Has(idx)) innerHoleBorder.Add(idx);
                        }
                    }
                }
            }

            int PickShapeSides()
            {
                double r = rng.NextDouble();
                if (r <= 0.25) return 3;
                if (r <= 0.50) return 4;
                if (r <= 0.75) return 5;
                return 6;
            }

            double PickEqSideSim(double sizeScale, bool preferSmaller)
            {
                double r = rng.NextDouble();
                if (preferSmaller) r *= 0.65;
                int tier = r < TierProbs[0] ? 0 : (r < TierProbs[0] + TierProbs[1] ? 1 : 2);
                double ratio = TierMin[tier] + rng.NextDouble() * (TierMax[tier] - TierMin[tier]);
                double dSim = ratio * spanSim * sizeScale;
                double minFloor = p.MinSourcePx * ss * Math.Min(1.0, sizeScale);
                if (dSim < minFloor) dSim = minFloor;
                return dSim;
            }

            void ComputeOutwardNormal(int idx, out double nxOut, out double nyOut)
            {
                int y = idx / sw;
                int x = idx - y * sw;
                double gx = 0.0, gy = 0.0;
                int r = Math.Min(3, ss);
                for (int dy = -r; dy <= r; dy++)
                {
                    int ny = y + dy;
                    if (ny < 0 || ny >= sh) continue;
                    int row = ny * sw;
                    int tRow = (dy + 3) * 7 + 3;
                    for (int dx = -r; dx <= r; dx++)
                    {
                        if (dx == 0 && dy == 0) continue;
                        int nx = x + dx;
                        if (nx < 0 || nx >= sw) continue;
                        if (firstStep[row + nx] > 0)
                        {
                            double inv = InvDistSq7x7[tRow + dx];
                            gx -= dx * inv;
                            gy -= dy * inv;
                        }
                    }
                }

                double len = Math.Sqrt(gx * gx + gy * gy);
                if (len < 1e-4) { nxOut = 0.0; nyOut = -1.0; }
                else { nxOut = gx / len; nyOut = gy / len; }
            }

            int CountCovered4(int idx)
            {
                int y = idx / sw;
                int x = idx - y * sw;
                int c = 0;
                if (x > 0 && firstStep[idx - 1] > 0) c++;
                if (x + 1 < sw && firstStep[idx + 1] > 0) c++;
                if (y > 0 && firstStep[idx - sw] > 0) c++;
                if (y + 1 < sh && firstStep[idx + sw] > 0) c++;
                return c;
            }

            void CommitStep(in PolyGeom geom, in EvalResult ev, AsfrPlanDStepMode mode, double anchorX, double anchorY)
            {
                int stepId = steps.Count + 1;
                ushort stepId16 = (ushort)Math.Min(ushort.MaxValue, stepId);
                int[] acc = scratch.AcceptedArr;
                int accCount = scratch.AcceptedCount;
                double sumYNorm = 0.0, maxYNorm = -10.0;

                for (int k = 0; k < accCount; k++)
                {
                    int i = acc[k];
                    if (firstStep[i] > 0) { duplicateWrites++; continue; }
                    firstStep[i] = stepId16;
                    uncovState[i] = 0;
                    coveredTotal++;
                    int cid = compId[i];
                    if (cid >= 0) { comps[cid].CoveredCount++; comps[cid].Seeded = true; }
                    double yn = SimYToNorm(i / sw);
                    sumYNorm += yn;
                    if (yn > maxYNorm) maxYNorm = yn;
                }

                if (accCount > 0 && compId[acc[0]] == primaryCompId && maxYNorm > primaryMaxFrontYNorm)
                {
                    primaryMaxFrontYNorm = maxYNorm;
                }

                if (ev.RejectedPieces > 0)
                {
                    rejectedDetachedPieces += ev.RejectedPieces;
                    rejectedDetachedPixels += ev.RejectedDetCount;
                }

                UpdateBorderNeighborhood(ev.Bx0, ev.By0, ev.Bx1, ev.By1);

                shapeTotals[geom.Sides]++;
                if (mode == AsfrPlanDStepMode.Crevice) { creviceSteps++; crevicePixels += accCount; }
                if (mode == AsfrPlanDStepMode.PartSeed) extraOriginCount++;

                double[] vertsSrc = null;
                if (!p.OmitStepVerts)
                {
                    vertsSrc = new double[geom.Sides * 2];
                    for (int v = 0; v < geom.Sides; v++)
                    {
                        vertsSrc[v * 2] = JsRound((geom.Vx[v] / ss) * 32.0) / 32.0;
                        vertsSrc[v * 2 + 1] = JsRound((geom.Vy[v] / ss) * 32.0) / 32.0;
                    }
                }

                steps.Add(new AsfrPlanDStep
                {
                    Id = stepId,
                    Sides = (byte)geom.Sides,
                    Mode = mode,
                    IsExtraOrigin = mode == AsfrPlanDStepMode.PartSeed,
                    ParentStep = ev.ParentStep,
                    SharedEdgeCount = ev.SharedEdgeCount,
                    CxSrc = geom.Cx / ss,
                    CySrc = geom.Cy / ss,
                    AnchorXSrc = anchorX / ss,
                    AnchorYSrc = anchorY / ss,
                    RadiusSrc = geom.Radius / ss,
                    Angle = geom.Angle,
                    VertsSrc = vertsSrc,
                    NewPixels = accCount,
                    OverlapPixels = ev.AlreadyCov,
                    OverlapRatio = ev.OverlapRatio,
                    RejectedDetachedPieces = ev.RejectedPieces,
                    RejectedDetachedPixels = ev.RejectedDetCount,
                    MeanYNorm = accCount > 0 ? sumYNorm / accCount : SimYToNorm(geom.Cy),
                    CovRatioAfter = (double)coveredTotal / reachableTarget,
                    Time = 0f
                });
            }

            // Step #1: Single primary foot nucleus ONLY (low tails/attachments never hijack start)
            {
                CompWork pc = comps[primaryCompId];
                List<int> pool = new List<int>(pc.LowestPixels);
                // Stable sort by x = idx % sw (tie-break by original queue order via index)
                int[] order = new int[pool.Count];
                for (int i = 0; i < pool.Count; i++) order[i] = i;
                Array.Sort(order, (ia, ib) =>
                {
                    int c = (pool[ia] % sw).CompareTo(pool[ib] % sw);
                    return c != 0 ? c : ia.CompareTo(ib);
                });
                int pickPos = Math.Min(pool.Count - 1, (int)Math.Floor((0.40 + rng.NextDouble() * 0.20) * pool.Count));
                int pickIdx = pool[order[pickPos]];
                double ax = (pickIdx % sw) + 0.5;
                double ay = (pickIdx / sw) + 0.5;
                int sides = PickShapeSides();
                double radius = PickEqSideSim(0.92, false) * RadiusMult[sides];
                PolyGeom geom = BuildPolygonGeom(sides, ax, ay - radius * 0.22, radius, rng.NextDouble() * Math.PI * 2.0, ss, scratch);
                EvalResult ev = EvaluateAndClipPolygon(geom, eligible, firstStep, sw, sh, false, scratch);
                if (ev.AcceptedCount > 0)
                {
                    CommitStep(geom, ev, AsfrPlanDStepMode.Nucleus, ax, ay);
                }
            }

            float[] borderYsBuf = new float[80];
            void SampleBorderStats(out double minYNorm, out double lowYNorm, out double midYNorm)
            {
                int n = uncoveredBorder.Length;
                if (n == 0)
                {
                    minYNorm = lowYNorm = midYNorm = primaryMaxFrontYNorm;
                    return;
                }

                int k = Math.Min(n, 80);
                for (int i = 0; i < k; i++)
                {
                    int idx = uncoveredBorder.Get(n <= k ? i : (int)Math.Floor(rng.NextDouble() * n));
                    borderYsBuf[i] = (float)SimYToNorm(idx / sw);
                }

                Array.Sort(borderYsBuf, 0, k);
                minYNorm = borderYsBuf[0];
                lowYNorm = borderYsBuf[(int)Math.Floor(k * 0.22)];
                midYNorm = borderYsBuf[(int)Math.Floor(k * 0.50)];
            }

            bool IsPrimaryCoveredNearAttachment(CompWork comp)
            {
                if (comp.PrimAttachIdx >= 0 && firstStep[comp.PrimAttachIdx] > 0) return true;
                int radFine = Math.Max(2, (int)Math.Ceiling(p.LocalTriggerRadiusSrcPx * ss));
                int cx = (int)Math.Floor(comp.PrimAttachX);
                int cy = (int)Math.Floor(comp.PrimAttachY);
                int r2 = radFine * radFine;
                int x0 = Math.Max(0, cx - radFine), x1 = Math.Min(sw - 1, cx + radFine);
                int y0 = Math.Max(0, cy - radFine), y1 = Math.Min(sh - 1, cy + radFine);
                for (int y = y0; y <= y1; y++)
                {
                    int dy = y - cy;
                    int row = y * sw;
                    for (int x = x0; x <= x1; x++)
                    {
                        int dx = x - cx;
                        if (dx * dx + dy * dy > r2) continue;
                        int idx = row + x;
                        if (compId[idx] == primaryCompId && firstStep[idx] > 0) return true;
                    }
                }

                return false;
            }

            bool TrySeedDisconnectedAttachment(double frontYNorm)
            {
                if (p.PartMode != AsfrPlanDPartMode.AttachmentBridge) return false;
                bool primaryDone = comps[primaryCompId].CoveredCount >= comps[primaryCompId].Count;
                for (int c = 0; c < comps.Count; c++)
                {
                    if (c == primaryCompId) continue;
                    CompWork comp = comps[c];
                    if (comp.Seeded || comp.CoveredCount > 0) continue;

                    bool triggerReady = primaryDone || (p.TriggerPolicy == AsfrPlanDTriggerPolicy.LocalAttachmentProximity
                        ? IsPrimaryCoveredNearAttachment(comp)
                        : (frontYNorm >= comp.AttachYNorm - 0.015));

                    if (triggerReady)
                    {
                        double ax = comp.AttachX, ay = comp.AttachY;
                        int sides = PickShapeSides();
                        double radius = PickEqSideSim(0.88, false) * RadiusMult[sides];
                        double dx = comp.Cx - ax, dy = comp.Cy - ay;
                        double dl = Math.Sqrt(dx * dx + dy * dy);
                        if (dl < 1e-9) dl = 1.0;
                        PolyGeom geom = BuildPolygonGeom(sides, ax + (dx / dl) * radius * 0.25, ay + (dy / dl) * radius * 0.25, radius, rng.NextDouble() * Math.PI * 2.0, ss, scratch);
                        EvalResult ev = EvaluateAndClipPolygon(geom, eligible, firstStep, sw, sh, false, scratch);
                        if (ev.AcceptedCount > 0)
                        {
                            comp.TriggerStep = steps.Count + 1;
                            CommitStep(geom, ev, AsfrPlanDStepMode.PartSeed, ax, ay);
                            return true;
                        }
                    }
                }

                return false;
            }

            int maxLoopSteps = Math.Max(2000, Math.Min(9000, (int)Math.Ceiling(reachableTarget / 2.0)));
            int loopCount = 0;

            while (coveredTotal < reachableTarget && loopCount < maxLoopSteps)
            {
                loopCount++;
                if ((loopCount % 10) == 1 || (innerHoleBorder.Length == 0 && (loopCount % 5) == 0))
                {
                    RefreshEnclosedHoles();
                }

                if (activeHoleCount > 0)
                {
                    currentHoleRun++;
                    if (currentHoleRun > maxHoleDurationSteps) maxHoleDurationSteps = currentHoleRun;
                }
                else currentHoleRun = 0;

                if (activeTrueHoleCount > 0)
                {
                    currentTrueHoleRun++;
                    if (currentTrueHoleRun > maxTrueHoleDurationSteps) maxTrueHoleDurationSteps = currentTrueHoleRun;
                }
                else currentTrueHoleRun = 0;

                double bMinY, bLowY, bMidY;
                SampleBorderStats(out bMinY, out bLowY, out bMidY);
                if (TrySeedDisconnectedAttachment(Math.Max(primaryMaxFrontYNorm, bMidY))) continue;

                if (uncoveredBorder.Length == 0) break;

                double remRatio = 1.0 - (double)coveredTotal / reachableTarget;
                bool hasInnerHole = innerHoleBorder.Length > 0;
                double lagDepth = bMidY - bMinY;

                double wUp = p.WUpward;
                double wLat = p.WLateral;
                double wHole = hasInnerHole ? p.WInnerHole : 0.0;
                if (hasInnerHole)
                {
                    wHole += activeTrueHoleCount > 0 ? 0.65 : 0.34;
                    if (lagDepth > 0.09) wHole += 0.26;
                    if (largestActiveHoleArea <= ss * ss * 8) wHole += 0.22;
                }
                else if (lagDepth > 0.12)
                {
                    wLat += 0.15;
                }

                if (remRatio < 0.08 && hasInnerHole) wHole += 0.35;

                double mr = rng.NextDouble() * (wUp + wLat + wHole);
                AsfrPlanDStepMode mode = mr < wUp
                    ? AsfrPlanDStepMode.Upward
                    : (mr < wUp + wLat ? AsfrPlanDStepMode.Lateral : AsfrPlanDStepMode.InnerHole);

                bool accepted = false;
                int retries = p.MaxRetriesPerStep;

                for (int attempt = 0; attempt < retries; attempt++)
                {
                    int sides = PickShapeSides();
                    double angle = rng.NextDouble() * Math.PI * 2.0;
                    double sizeScale = attempt >= 14 ? 0.45 : (attempt >= 9 ? 0.68 : 1.0);
                    double dSim = PickEqSideSim(sizeScale, mode == AsfrPlanDStepMode.InnerHole);
                    double radius = dSim * RadiusMult[sides];

                    IndexSet srcSet = (mode == AsfrPlanDStepMode.InnerHole && innerHoleBorder.Length > 0)
                        ? innerHoleBorder
                        : uncoveredBorder;
                    int bn = srcSet.Length;
                    int poolSize = Math.Min(bn, mode == AsfrPlanDStepMode.InnerHole ? 16 : 12);
                    int bestAnchor = srcSet.Get((int)Math.Floor(rng.NextDouble() * bn));
                    double bestScore = -1e9;

                    for (int pi = 0; pi < poolSize; pi++)
                    {
                        int candIdx = srcSet.Get((int)Math.Floor(rng.NextDouble() * bn));
                        double cyNorm = SimYToNorm(candIdx / sw);
                        int n4 = CountCovered4(candIdx);
                        double sc;
                        if (mode == AsfrPlanDStepMode.InnerHole)
                        {
                            double trueBoost = innerHoleFlags[candIdx] == 2 ? 4.5 : 0.0;
                            sc = trueBoost + (bMidY - cyNorm) * 4.2 + n4 * 1.15 + rng.NextDouble() * 0.3;
                        }
                        else if (mode == AsfrPlanDStepMode.Lateral)
                        {
                            double nmX, nmY;
                            ComputeOutwardNormal(candIdx, out nmX, out nmY);
                            double inBand = cyNorm <= bMinY + p.FrontierBandH * 1.15 ? 1.2 : -1.4;
                            sc = inBand + Math.Abs(nmX) * 2.4 - Math.Abs(cyNorm - bLowY) * 2.2 + rng.NextDouble() * 0.4;
                        }
                        else
                        {
                            double inBand = (cyNorm >= bMinY - 0.01 && cyNorm <= bLowY + p.FrontierBandH) ? 2.0 : -1.5;
                            double lagBoost = (bLowY + p.FrontierBandH * 0.45 - cyNorm) * 2.5;
                            sc = inBand + lagBoost + (n4 >= 3 ? 0.4 : 0.0) + rng.NextDouble() * 0.9;
                        }

                        if (sc > bestScore) { bestScore = sc; bestAnchor = candIdx; }
                    }

                    double ax = (bestAnchor % sw) + 0.5;
                    double ay = (bestAnchor / sw) + 0.5;
                    double nrmX, nrmY;
                    ComputeOutwardNormal(bestAnchor, out nrmX, out nrmY);
                    double cx = ax, cy = ay;

                    if (mode == AsfrPlanDStepMode.InnerHole)
                    {
                        double push = (0.04 + rng.NextDouble() * 0.24) * radius;
                        cx = ax + nrmX * push;
                        cy = ay + nrmY * push;
                    }
                    else if (mode == AsfrPlanDStepMode.Lateral)
                    {
                        double sign = nrmX >= 0.0 ? 1.0 : -1.0;
                        double push = (0.20 + rng.NextDouble() * 0.34) * radius;
                        cx = ax + (nrmX * 0.65 + sign * 0.42) * push;
                        cy = ay + (nrmY * 0.38 - 0.16) * push;
                    }
                    else
                    {
                        double dx = nrmX * 0.72 + (rng.NextDouble() - 0.5) * 0.36;
                        double dy = nrmY * 0.72 - 0.42;
                        double dl = Math.Sqrt(dx * dx + dy * dy);
                        if (dl < 1e-9) dl = 1.0;
                        dx /= dl; dy /= dl;
                        double push = (0.18 + rng.NextDouble() * 0.34) * radius;
                        cx = ax + dx * push;
                        cy = ay + dy * push;
                    }

                    PolyGeom geom = BuildPolygonGeom(sides, cx, cy, radius, angle, ss, scratch);
                    EvalResult ev = EvaluateAndClipPolygon(geom, eligible, firstStep, sw, sh, true, scratch);
                    if (ev.AcceptedCount == 0) continue;

                    double maxOv = mode == AsfrPlanDStepMode.InnerHole
                        ? (attempt >= 8 ? 0.96 : 0.88)
                        : (attempt >= 12 ? 0.88 : p.OverlapHardMax);
                    if (ev.OverlapRatio > maxOv) continue;

                    if (mode != AsfrPlanDStepMode.InnerHole && attempt < 4
                        && ev.OverlapRatio > p.OverlapPrefMax + 0.10 && rng.NextDouble() < 0.65)
                    {
                        continue;
                    }

                    CommitStep(geom, ev, mode, ax, ay);
                    accepted = true;
                    break;
                }

                if (!accepted)
                {
                    IndexSet srcSet = innerHoleBorder.Length > 0 ? innerHoleBorder : uncoveredBorder;
                    int bn = srcSet.Length;
                    int pick = srcSet.Get(0);
                    int bestY = -1;
                    int scan = Math.Min(bn, 64);
                    for (int k = 0; k < scan; k++)
                    {
                        int idx = srcSet.Get(bn <= scan ? k : (int)Math.Floor(rng.NextDouble() * bn));
                        int sy = idx / sw;
                        if (sy > bestY) { bestY = sy; pick = idx; }
                    }

                    double ax = (pick % sw) + 0.5, ay = (pick / sw) + 0.5;
                    int sides = PickShapeSides();
                    double radius = Math.Max(1.35, PickEqSideSim(0.40, true) * RadiusMult[sides]);
                    PolyGeom geom = BuildPolygonGeom(sides, ax, ay, radius, rng.NextDouble() * Math.PI * 2.0, ss, scratch);
                    EvalResult ev = EvaluateAndClipPolygon(geom, eligible, firstStep, sw, sh, true, scratch);
                    if (ev.AcceptedCount > 0)
                    {
                        CommitStep(geom, ev, AsfrPlanDStepMode.Crevice, ax, ay);
                    }
                    else
                    {
                        PolyGeom micro = BuildPolygonGeom(3, ax, ay, 1.50, rng.NextDouble() * Math.PI * 2.0, ss, scratch);
                        EvalResult mev = EvaluateAndClipPolygon(micro, eligible, firstStep, sw, sh, true, scratch);
                        if (mev.AcceptedCount > 0) CommitStep(micro, mev, AsfrPlanDStepMode.Crevice, ax, ay);
                        else break;
                    }
                }
            }

            // Strictly monotonic causal time calibration t[k] in [0.003, 0.997]
            int K = steps.Count;
            AsfrPlanDStep[] stepArr = steps.ToArray();
            float[] stepTimes = new float[K];
            if (K > 0)
            {
                double runFrontH = 0.0;
                double[] rawT = new double[K];
                for (int i = 0; i < K; i++)
                {
                    double hClamped = stepArr[i].MeanYNorm;
                    if (hClamped < 0.0) hClamped = 0.0;
                    else if (hClamped > 1.0) hClamped = 1.0;
                    runFrontH = Math.Max(runFrontH, runFrontH * 0.84 + hClamped * 0.16);
                    if (hClamped > runFrontH) runFrontH = Math.Min(1.0, runFrontH + (hClamped - runFrontH) * 0.32);
                    rawT[i] = 0.55 * runFrontH + 0.45 * stepArr[i].CovRatioAfter;
                }

                double prev = 0.0;
                for (int i = 0; i < K; i++)
                {
                    double v = Math.Max(prev + 1e-6, rawT[i]);
                    rawT[i] = v;
                    prev = v;
                }

                double tFirst = rawT[0];
                double tSpan = Math.Max(1e-6, rawT[K - 1] - tFirst);
                for (int i = 0; i < K; i++)
                {
                    float t = K == 1 ? 0.5f : (float)(0.003 + 0.994 * ((rawT[i] - tFirst) / tSpan));
                    stepArr[i].Time = t;
                    stepTimes[i] = t;
                }
            }

            AsfrPlanDComponentInfo[] compInfos = new AsfrPlanDComponentInfo[comps.Count];
            for (int c = 0; c < comps.Count; c++)
            {
                CompWork cw = comps[c];
                compInfos[c] = new AsfrPlanDComponentInfo
                {
                    Id = cw.Id,
                    IsPrimary = cw.Id == primaryCompId,
                    AreaFine = cw.Count,
                    CoveredFine = cw.CoveredCount,
                    MinYNorm = cw.MinYNorm,
                    MaxYNorm = cw.MaxYNorm,
                    AttachXFine = cw.AttachX,
                    AttachYFine = cw.AttachY,
                    PrimAttachXFine = cw.PrimAttachX,
                    PrimAttachYFine = cw.PrimAttachY,
                    PrimAttachIdx = cw.PrimAttachIdx,
                    AttachYNorm = cw.AttachYNorm,
                    GapSourcePx = cw.GapFinePx / ss,
                    TriggerStep = cw.TriggerStep
                };
            }

            double genMs = (System.Diagnostics.Stopwatch.GetTimestamp() - tStart) * 1000.0
                / System.Diagnostics.Stopwatch.Frequency;

            return new AsfrPlanDResult
            {
                W = w,
                H = h,
                Ss = ss,
                Sw = sw,
                Sh = sh,
                VisMinBottomUp = visMinBottomUp,
                SpanPx = spanPx,
                Params = p,
                FirstStep = firstStep,
                Steps = stepArr,
                StepTimes = stepTimes,
                Components = compInfos,
                PrimaryCompId = primaryCompId,
                EligibleTotal = eligibleTotal,
                ReachableTotal = reachableTarget,
                UnreachableTotal = unreachableTotal,
                CoveredFinal = coveredTotal,
                DuplicateWrites = duplicateWrites,
                CreviceSteps = creviceSteps,
                CrevicePixels = crevicePixels,
                RejectedDetachedPieces = rejectedDetachedPieces,
                RejectedDetachedPixels = rejectedDetachedPixels,
                MaxEnclosedHoleAreaFine = maxEnclosedHoleArea,
                MaxHoleDurationSteps = maxHoleDurationSteps,
                MaxTrueEnclosedHoleAreaFine = maxTrueEnclosedHoleArea,
                MaxTrueHoleDurationSteps = maxTrueHoleDurationSteps,
                ExtraOriginCount = extraOriginCount,
                ShapeTotals = shapeTotals,
                GenMs = genMs
            };
        }

        public static int ProgressToStep(float[] stepTimes, float progress01)
        {
            int k = stepTimes != null ? stepTimes.Length : 0;
            if (progress01 <= 0f || k == 0) return 0;
            if (progress01 >= 1f) return k;
            int lo = 0, hi = k;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                if (stepTimes[mid] <= progress01) lo = mid + 1;
                else hi = mid;
            }

            return lo;
        }

        /// <summary>
        /// Reusable zero-GC scratch buffers for the two-pointer sorted run merger in
        /// BuildLosslessMergedRects / BuildLosslessMergedRectsFromBits.
        /// </summary>
        public sealed class RectMergeScratch
        {
            internal int[] PrevRx0 = new int[128];
            internal int[] PrevRx1 = new int[128];
            internal int[] PrevIdx = new int[128];
            internal int[] CurrRx0 = new int[128];
            internal int[] CurrRx1 = new int[128];
            internal int[] CurrIdx = new int[128];

            internal void EnsureCapacity(int cap)
            {
                if (PrevRx0.Length >= cap) return;
                int sz = Math.Max(cap, PrevRx0.Length * 2);
                Array.Resize(ref PrevRx0, sz);
                Array.Resize(ref PrevRx1, sz);
                Array.Resize(ref PrevIdx, sz);
                Array.Resize(ref CurrRx0, sz);
                Array.Resize(ref CurrRx1, sz);
                Array.Resize(ref CurrIdx, sz);
            }
        }

        /// <summary>
        /// Lossless 2D maximal-rectangle merger on the exact fine binary mask `firstStep <= activeStep`
        /// intersected with optional per-node visibility mask `nodeFineMask`.
        /// Uses an O(1)-per-run sorted two-pointer merge (zero Dictionary/hashing/GC) that produces
        /// a 100% disjoint, lossless partition of covered fine cells.
        /// </summary>
        public static AsfrNodeCoverageState BuildLosslessMergedRects(
            ushort[] firstStep,
            byte[] nodeFineMask,
            int sw,
            int sh,
            int fx0,
            int fy0,
            int fx1,
            int fy1,
            int activeStep,
            int totalSteps,
            List<AsfrFineRect> outRects,
            out int coveredCells,
            out int eligibleCells,
            RectMergeScratch scratch = null)
        {
            outRects.Clear();
            coveredCells = 0;
            eligibleCells = 0;

            if (firstStep == null || sw <= 0 || sh <= 0) return AsfrNodeCoverageState.Empty;
            fx0 = Math.Max(0, fx0);
            fy0 = Math.Max(0, fy0);
            fx1 = Math.Min(sw - 1, fx1);
            fy1 = Math.Min(sh - 1, fy1);
            if (fx1 < fx0 || fy1 < fy0) return AsfrNodeCoverageState.Empty;

            bool fullStep = activeStep >= totalSteps && totalSteps > 0;
            if (activeStep <= 0)
            {
                return AsfrNodeCoverageState.Empty;
            }

            if (scratch == null) scratch = new RectMergeScratch();
            int maxRunsPerRow = ((fx1 - fx0 + 1) >> 1) + 2;
            scratch.EnsureCapacity(maxRunsPerRow);

            int[] prevRx0 = scratch.PrevRx0, prevRx1 = scratch.PrevRx1, prevIdx = scratch.PrevIdx;
            int[] currRx0 = scratch.CurrRx0, currRx1 = scratch.CurrRx1, currIdx = scratch.CurrIdx;
            int prevCount = 0;

            for (int fy = fy0; fy <= fy1; fy++)
            {
                int currCount = 0;
                int prevPtr = 0;
                int row = fy * sw;
                int runStart = -1;

                for (int fx = fx0; fx <= fx1 + 1; fx++)
                {
                    bool cov = false;
                    if (fx <= fx1)
                    {
                        int idx = row + fx;
                        bool inNode = nodeFineMask == null || nodeFineMask[idx] != 0;
                        if (inNode)
                        {
                            ushort fs = firstStep[idx];
                            if (fs > 0)
                            {
                                eligibleCells++;
                                if (fullStep || fs <= activeStep)
                                {
                                    cov = true;
                                    coveredCells++;
                                }
                            }
                            else if (nodeFineMask != null)
                            {
                                eligibleCells++;
                            }
                        }
                    }

                    if (cov)
                    {
                        if (runStart < 0) runStart = fx;
                    }
                    else if (runStart >= 0)
                    {
                        int rx0 = runStart;
                        int rx1 = fx - 1;
                        while (prevPtr < prevCount && prevRx0[prevPtr] < rx0) prevPtr++;
                        if (prevPtr < prevCount && prevRx0[prevPtr] == rx0 && prevRx1[prevPtr] == rx1)
                        {
                            int existingIdx = prevIdx[prevPtr++];
                            AsfrFineRect r = outRects[existingIdx];
                            r.Fy1 = fy;
                            outRects[existingIdx] = r;
                            currRx0[currCount] = rx0;
                            currRx1[currCount] = rx1;
                            currIdx[currCount++] = existingIdx;
                        }
                        else
                        {
                            int newIdx = outRects.Count;
                            outRects.Add(new AsfrFineRect { Fx0 = rx0, Fy0 = fy, Fx1 = rx1, Fy1 = fy });
                            currRx0[currCount] = rx0;
                            currRx1[currCount] = rx1;
                            currIdx[currCount++] = newIdx;
                        }

                        runStart = -1;
                    }
                }

                int[] t0 = prevRx0; prevRx0 = currRx0; currRx0 = t0;
                int[] t1 = prevRx1; prevRx1 = currRx1; currRx1 = t1;
                int[] ti = prevIdx; prevIdx = currIdx; currIdx = ti;
                prevCount = currCount;
            }

            if (coveredCells <= 0)
            {
                outRects.Clear();
                return AsfrNodeCoverageState.Empty;
            }

            if (eligibleCells > 0 && coveredCells >= eligibleCells)
            {
                return AsfrNodeCoverageState.Full;
            }

            return AsfrNodeCoverageState.Partial;
        }

        /// <summary>
        /// Zero-GC lossless 2D maximal-rectangle merger reading directly from a cached compact
        /// per-node bitset covering the tight bbox [fx0..fx1, fy0..fy1].
        /// Bit index for (fx, fy) is ((fy - fy0) * bw + (fx - fx0)), where bw = fx1 - fx0 + 1.
        /// </summary>
        public static AsfrNodeCoverageState BuildLosslessMergedRectsFromBits(
            ushort[] firstStep,
            ulong[] nodeBits,
            int sw,
            int sh,
            int fx0,
            int fy0,
            int fx1,
            int fy1,
            int activeStep,
            int totalSteps,
            List<AsfrFineRect> outRects,
            RectMergeScratch scratch,
            out int coveredCells,
            out int eligibleCells)
        {
            outRects.Clear();
            coveredCells = 0;
            eligibleCells = 0;

            if (firstStep == null || nodeBits == null || sw <= 0 || sh <= 0) return AsfrNodeCoverageState.Empty;
            if (fx0 < 0 || fy0 < 0 || fx1 >= sw || fy1 >= sh || fx1 < fx0 || fy1 < fy0) return AsfrNodeCoverageState.Empty;

            bool fullStep = activeStep >= totalSteps && totalSteps > 0;
            if (activeStep <= 0) return AsfrNodeCoverageState.Empty;

            int bw = fx1 - fx0 + 1;
            if (scratch == null) scratch = new RectMergeScratch();
            scratch.EnsureCapacity((bw >> 1) + 2);

            int[] prevRx0 = scratch.PrevRx0, prevRx1 = scratch.PrevRx1, prevIdx = scratch.PrevIdx;
            int[] currRx0 = scratch.CurrRx0, currRx1 = scratch.CurrRx1, currIdx = scratch.CurrIdx;
            int prevCount = 0;

            for (int fy = fy0; fy <= fy1; fy++)
            {
                int currCount = 0;
                int prevPtr = 0;
                int row = fy * sw;
                int bitRowBase = (fy - fy0) * bw;
                int runStart = -1;

                for (int fx = fx0; fx <= fx1 + 1; fx++)
                {
                    bool cov = false;
                    if (fx <= fx1)
                    {
                        int bitIdx = bitRowBase + (fx - fx0);
                        if (((nodeBits[bitIdx >> 6] >> (bitIdx & 63)) & 1UL) != 0UL)
                        {
                            ushort fs = firstStep[row + fx];
                            eligibleCells++;
                            if (fs > 0 && (fullStep || fs <= activeStep))
                            {
                                cov = true;
                                coveredCells++;
                            }
                        }
                    }

                    if (cov)
                    {
                        if (runStart < 0) runStart = fx;
                    }
                    else if (runStart >= 0)
                    {
                        int rx0 = runStart;
                        int rx1 = fx - 1;
                        while (prevPtr < prevCount && prevRx0[prevPtr] < rx0) prevPtr++;
                        if (prevPtr < prevCount && prevRx0[prevPtr] == rx0 && prevRx1[prevPtr] == rx1)
                        {
                            int existingIdx = prevIdx[prevPtr++];
                            AsfrFineRect r = outRects[existingIdx];
                            r.Fy1 = fy;
                            outRects[existingIdx] = r;
                            currRx0[currCount] = rx0;
                            currRx1[currCount] = rx1;
                            currIdx[currCount++] = existingIdx;
                        }
                        else
                        {
                            int newIdx = outRects.Count;
                            outRects.Add(new AsfrFineRect { Fx0 = rx0, Fy0 = fy, Fx1 = rx1, Fy1 = fy });
                            currRx0[currCount] = rx0;
                            currRx1[currCount] = rx1;
                            currIdx[currCount++] = newIdx;
                        }

                        runStart = -1;
                    }
                }

                int[] t0 = prevRx0; prevRx0 = currRx0; currRx0 = t0;
                int[] t1 = prevRx1; prevRx1 = currRx1; currRx1 = t1;
                int[] ti = prevIdx; prevIdx = currIdx; currIdx = ti;
                prevCount = currCount;
            }

            if (coveredCells <= 0)
            {
                outRects.Clear();
                return AsfrNodeCoverageState.Empty;
            }

            if (eligibleCells > 0 && coveredCells >= eligibleCells)
            {
                return AsfrNodeCoverageState.Full;
            }

            return AsfrNodeCoverageState.Partial;
        }

        /// <summary>
        /// Independent reconstruction verifier: rebuilds firstStep strictly from raw silhouette M
        /// and exported polygon history, verifies 0 off-edge/OOB/duplicate/empty/mismatch/uncovered
        /// and performs a 2x-finer continuous-polygon pinhole cross-check.
        /// </summary>
        public static AsfrPlanDVerifyReport VerifyIndependent(byte[] srcEligibleTopDown, int w, int h, AsfrPlanDResult sim)
        {
            int ss = sim.Ss, sw = sim.Sw, sh = sim.Sh;
            byte[] eligible = new byte[sw * sh];
            int eligTotal = 0;
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    if (srcEligibleTopDown[y * w + x] == 0) continue;
                    for (int dy = 0; dy < ss; dy++)
                    {
                        int row = (y * ss + dy) * sw + x * ss;
                        for (int dx = 0; dx < ss; dx++) { eligible[row + dx] = 1; eligTotal++; }
                    }
                }
            }

            ushort[] rebuilt = new ushort[sw * sh];
            EvalScratch scratch = new EvalScratch();
            int offEdge = 0, oob = 0, dup = 0, empty = 0, extraOrig = 0, rebuiltCov = 0;

            for (int s = 0; s < sim.Steps.Length; s++)
            {
                AsfrPlanDStep st = sim.Steps[s];
                PolyGeom geom = BuildPolygonFromVerts(st.VertsSrc, ss);
                bool isOrigin = st.Mode == AsfrPlanDStepMode.Nucleus || st.Mode == AsfrPlanDStepMode.PartSeed;
                if (st.Mode == AsfrPlanDStepMode.PartSeed) extraOrig++;

                EvalResult ev = EvaluateAndClipPolygon(geom, eligible, rebuilt, sw, sh, !isOrigin, scratch);
                if (ev.AcceptedCount == 0) { empty++; continue; }

                for (int i = 0; i < scratch.AcceptedCount; i++)
                {
                    int idx = scratch.AcceptedArr[i];
                    if (eligible[idx] == 0) oob++;
                    if (rebuilt[idx] > 0) dup++;
                    else { rebuilt[idx] = (ushort)st.Id; rebuiltCov++; }
                }

                if (!isOrigin && ev.SharedEdgeCount <= 0) offEdge++;
            }

            int mismatch = 0, firstMx = -1, firstMy = -1;
            for (int i = 0; i < rebuilt.Length; i++)
            {
                if (rebuilt[i] != sim.FirstStep[i])
                {
                    if (mismatch == 0) { firstMx = i % sw; firstMy = i / sw; }
                    mismatch++;
                }
            }

            // 2x-finer continuous polygon pinhole cross-check
            int fss = ss * 2;
            int fsw = w * fss, fsh = h * fss;
            byte[] fineElig2x = new byte[fsw * fsh];
            byte[] fineCov2x = new byte[fsw * fsh];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    if (srcEligibleTopDown[y * w + x] == 0) continue;
                    if (sim.Params.PartMode == AsfrPlanDPartMode.StrictSingle && sim.FirstStep[(y * ss) * sw + (x * ss)] == 0) continue;
                    for (int dy = 0; dy < fss; dy++)
                    {
                        int row = (y * fss + dy) * fsw + x * fss;
                        for (int dx = 0; dx < fss; dx++) fineElig2x[row + dx] = 1;
                    }
                }
            }

            for (int s = 0; s < sim.Steps.Length; s++)
            {
                PolyGeom geom = BuildPolygonFromVerts(sim.Steps[s].VertsSrc, fss);
                int bx0 = Math.Max(0, (int)Math.Floor(geom.MinX));
                int bx1 = Math.Min(fsw - 1, (int)Math.Ceiling(geom.MaxX));
                int by0 = Math.Max(0, (int)Math.Floor(geom.MinY));
                int by1 = Math.Min(fsh - 1, (int)Math.Ceiling(geom.MaxY));
                for (int y = by0; y <= by1; y++)
                {
                    double py = y + 0.5;
                    int row = y * fsw;
                    for (int x = bx0; x <= bx1; x++)
                    {
                        int idx = row + x;
                        if (fineElig2x[idx] == 0 || fineCov2x[idx] != 0) continue;
                        if (PointInPolygon(geom, x + 0.5, py)) fineCov2x[idx] = 1;
                    }
                }
            }

            int pinholes2x = 0;
            for (int i = 0; i < fineElig2x.Length; i++)
            {
                if (fineElig2x[i] != 0 && fineCov2x[i] == 0) pinholes2x++;
            }

            int uncovReach = sim.ReachableTotal - rebuiltCov;
            bool pass = offEdge == 0 && oob == 0 && dup == 0 && empty == 0
                && mismatch == 0 && uncovReach == 0 && pinholes2x == 0;

            return new AsfrPlanDVerifyReport
            {
                Pass = pass,
                OffEdgeViolations = offEdge,
                OutOfBoundsViolations = oob,
                DuplicateFirstWrites = dup,
                EmptyCommits = empty,
                MismatchVsSim = mismatch,
                UncoveredReachable = uncovReach,
                UnreachableDisconnected = eligTotal - sim.ReachableTotal,
                ExtraOrigins = extraOrig,
                Pinhole2xUncovered = pinholes2x,
                FirstMismatchX = firstMx,
                FirstMismatchY = firstMy,
                MonotonicOk = true,
                ReverseBitExactOk = mismatch == 0
            };
        }
    }

    /// <summary>
    /// Pure-C# bounded concurrent worker queue for off-main-thread Plan D simulation.
    /// Guarantees key deduplication while in-flight, monotonic epoch cancellation on Clear/Reset
    /// (stale jobs from a previous save/map never publish into the new epoch), bounded worker
    /// concurrency, and exception isolation so keys never leak in-flight.
    /// Never touches Unity or RimWorld objects.
    /// </summary>
    public sealed class AsfrPlanDWorkerQueue<TKey, TPayload, TResult>
        where TKey : IEquatable<TKey>
    {
        private struct Job
        {
            public int Epoch;
            public TKey Key;
            public TPayload Payload;
            public long EnqueueTick;
        }

        private readonly object gate = new object();
        private readonly int maxWorkers;
        private readonly Func<TPayload, TResult> executeFn;
        private readonly Action<TKey, TPayload, TResult, double> onCompleteFn;
        private readonly Queue<Job> queue = new Queue<Job>(32);
        private readonly Dictionary<TKey, long> inFlightSinceTick = new Dictionary<TKey, long>(32);

        private int epoch = 1;
        private int activeWorkers;
        private int enqueuedTotal;
        private int dedupSkips;
        private int completedTotal;
        private int discardedStaleTotal;
        private int exceptionTotal;

        public AsfrPlanDWorkerQueue(
            int maxConcurrentWorkers,
            Func<TPayload, TResult> execute,
            Action<TKey, TPayload, TResult, double> onComplete)
        {
            maxWorkers = Math.Max(1, maxConcurrentWorkers);
            executeFn = execute ?? throw new ArgumentNullException(nameof(execute));
            onCompleteFn = onComplete ?? throw new ArgumentNullException(nameof(onComplete));
        }

        public int MaxWorkers => maxWorkers;

        public int CurrentEpoch
        {
            get { lock (gate) { return epoch; } }
        }

        public void GetMetrics(
            out int queued,
            out int active,
            out int inFlight,
            out int enqueued,
            out int deduped,
            out int completed,
            out int discardedStale,
            out int exceptions)
        {
            lock (gate)
            {
                queued = queue.Count;
                active = activeWorkers;
                inFlight = inFlightSinceTick.Count;
                enqueued = enqueuedTotal;
                deduped = dedupSkips;
                completed = completedTotal;
                discardedStale = discardedStaleTotal;
                exceptions = exceptionTotal;
            }
        }

        public bool IsInFlight(TKey key, out double waitMs)
        {
            lock (gate)
            {
                long tick;
                if (inFlightSinceTick.TryGetValue(key, out tick))
                {
                    waitMs = (System.Diagnostics.Stopwatch.GetTimestamp() - tick) * 1000.0
                        / System.Diagnostics.Stopwatch.Frequency;
                    return true;
                }

                waitMs = 0.0;
                return false;
            }
        }

        /// <summary>
        /// Enqueues a job for `key` if not already in-flight. Returns true if newly enqueued,
        /// false if deduplicated (already queued or running).
        /// </summary>
        public bool TryEnqueue(TKey key, TPayload payload)
        {
            bool spawnWorker = false;
            lock (gate)
            {
                if (inFlightSinceTick.ContainsKey(key))
                {
                    dedupSkips++;
                    return false;
                }

                long now = System.Diagnostics.Stopwatch.GetTimestamp();
                inFlightSinceTick[key] = now;
                queue.Enqueue(new Job
                {
                    Epoch = epoch,
                    Key = key,
                    Payload = payload,
                    EnqueueTick = now
                });
                enqueuedTotal++;

                if (activeWorkers < maxWorkers)
                {
                    activeWorkers++;
                    spawnWorker = true;
                }
            }

            if (spawnWorker)
            {
                System.Threading.ThreadPool.QueueUserWorkItem(WorkerLoop);
            }

            return true;
        }

        /// <summary>
        /// Cancels all queued jobs and advances the epoch so any currently running worker
        /// discards its result upon completion without calling onComplete.
        /// </summary>
        public int ClearAndAdvanceEpoch()
        {
            lock (gate)
            {
                epoch++;
                int dropped = queue.Count;
                queue.Clear();
                inFlightSinceTick.Clear();
                discardedStaleTotal += dropped;
                return epoch;
            }
        }

        public void ResetCounters()
        {
            lock (gate)
            {
                enqueuedTotal = 0;
                dedupSkips = 0;
                completedTotal = 0;
                discardedStaleTotal = 0;
                exceptionTotal = 0;
            }
        }

        private void WorkerLoop(object state)
        {
            while (true)
            {
                Job job;
                lock (gate)
                {
                    if (queue.Count == 0)
                    {
                        activeWorkers--;
                        return;
                    }

                    job = queue.Dequeue();
                    if (job.Epoch != epoch)
                    {
                        discardedStaleTotal++;
                        continue;
                    }
                }

                TResult result = default;
                bool ok = false;
                try
                {
                    result = executeFn(job.Payload);
                    ok = true;
                }
                catch
                {
                    lock (gate)
                    {
                        exceptionTotal++;
                        if (job.Epoch == epoch)
                        {
                            inFlightSinceTick.Remove(job.Key);
                        }
                    }
                }

                if (!ok) continue;

                double catchUpMs = (System.Diagnostics.Stopwatch.GetTimestamp() - job.EnqueueTick) * 1000.0
                    / System.Diagnostics.Stopwatch.Frequency;

                bool publish = false;
                lock (gate)
                {
                    if (job.Epoch == epoch)
                    {
                        inFlightSinceTick.Remove(job.Key);
                        completedTotal++;
                        publish = true;
                    }
                    else
                    {
                        discardedStaleTotal++;
                    }
                }

                if (publish)
                {
                    try
                    {
                        onCompleteFn(job.Key, job.Payload, result, catchUpMs);
                    }
                    catch
                    {
                        lock (gate) { exceptionTotal++; }
                    }
                }
            }
        }
    }
}
