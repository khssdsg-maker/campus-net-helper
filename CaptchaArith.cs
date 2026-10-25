using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace CampusNetHelper
{
    /// <summary>
    /// 口算验证码识别（200×60，"a ○ b = ?"）—— CTC 模型的 C# 手写推理。
    ///
    /// 背景：2026-10-18 学校把 4 位字符验证码换成口算题，模板引擎明确拒识（CaptchaOcr
    /// 的题型闸门）。2026-10-24~26 用端到端 CNN+CTC + TTA 投票门控练到部署留出集
    /// 88.8%~91.1% 精度（覆盖 69~72%），第三方验证批过 85% 上线线后移植。
    /// 训练/冻结/量化记录：验证码质检\arith-lab\准确率报告-2026-10-24.md 补记五/六。
    ///
    /// 推理结构与 Python 完全同构（改一处必须同步另一处）：
    ///   输入：墨强灰度 x = clamp((235-lum)/120, 0,1)，60×200
    ///   5 个平移视角 (0,0)(-2,0)(2,0)(0,-2)(0,2) 各自前向 → 贪心 CTC 解码 →
    ///   算式合法性检查（含整除校验）→ 5 个答案投票
    ///   门控：一致率 agree >= 0.8（≥4/5 视角同一答案）才值得提交；否则上层免费换一张。
    ///
    /// 权重：int8 逐通道量化（CaptchaArithWeights.cs，生成物），加载时反量化成 float。
    /// 量化已验证：1132 张全量标注图上门控决策差 0.6%，两个部署留出集精度不变。
    ///
    /// ⚠️ 为什么每次提交前都要 5 次前向：单视角 softmax 已彻底饱和（全是 0.99+），
    ///    没有区分度（2026-10-26 实测 0.5~0.9 四个门槛数字完全相同）；
    ///    "平移后答案稳不稳"才是有效置信来源。27 万参数纯卷积 ×5 在 CPU 上亚秒级。
    /// </summary>
    internal static class CaptchaArith
    {
        private const int ImgW = 200;
        private const int ImgH = 60;
        private const int TSteps = 25;   // 时间步（50 列两两合并）
        private const int NChar = 16;    // 字符类数（blank 之外）
        private const string Chars = "0123456789+-*/=?";

        // 与 Python 端 SHIFTS 一一对应（顺序都不能换：黄金测试断言依赖它）
        private static readonly int[] ShiftDy = { 0, -2, 2, 0, 0 };
        private static readonly int[] ShiftDx = { 0, 0, 0, -2, 2 };

        /// <summary>提交门槛：5 个视角里至少 4 个算出同一答案（2026-10-26 验证批 88.8%@71%）。</summary>
        public const double MinAgree = 0.8;

        // ---- 权重（懒加载，一次） ----
        private sealed class ConvLayer
        {
            public int Oc, Ic, Kh, Kw;
            public float[] W;   // [oc, ic, kh, kw] 拉平
            public float[] B;   // [oc]
        }
        private static ConvLayer[] _convs;
        private static float[] _clsW;   // [17,128] 拉平
        private static float[] _clsB;   // [17]
        private static int _state;      // 0=未加载 1=可用 2=失败

        internal sealed class ArithResult
        {
            public string Answer = "";          // 多数票答案（无多数 = 空串）
            public double Agree;                // 一致率 0~1
            public int ParsedViews;             // 5 个视角里能算出答案的个数
            public string[] Views = new string[5];  // 各视角解码串（诊断/日志用）
            public string Error = "";
            public double ElapsedMs;
        }

        private static void Load()
        {
            if (_state != 0) return;
            _state = 2;
            try
            {
                byte[] d = CaptchaArithWeights.Blob;
                int off = 0;
                if (d[0] != (byte)'C' || d[1] != (byte)'N' || d[2] != (byte)'A' || d[3] != (byte)'1')
                    throw new Exception("权重包 magic 不对");
                off = 4;
                int nConv = ReadI32(d, ref off);
                int hasCls = ReadI32(d, ref off);
                _convs = new ConvLayer[nConv];
                for (int i = 0; i < nConv; i++)
                {
                    ConvLayer L = new ConvLayer();
                    L.Oc = ReadI32(d, ref off);
                    L.Ic = ReadI32(d, ref off);
                    L.Kh = ReadI32(d, ref off);
                    L.Kw = ReadI32(d, ref off);
                    float[] scale = new float[L.Oc];
                    for (int c = 0; c < L.Oc; c++) scale[c] = ReadF32(d, ref off);
                    L.B = new float[L.Oc];
                    for (int c = 0; c < L.Oc; c++) L.B[c] = ReadF32(d, ref off);
                    int nq = L.Oc * L.Ic * L.Kh * L.Kw;
                    // 反量化：w = int8 * scale[oc]（训练侧 export_quant.py 已验证此方案不掉精度）
                    L.W = new float[nq];
                    int q = 0;
                    int per = L.Ic * L.Kh * L.Kw;
                    for (int c = 0; c < L.Oc; c++)
                    {
                        float s = scale[c];
                        for (int k = 0; k < per; k++)
                            L.W[c * per + k] = (sbyte)d[off + q + k] * s;
                        q += per;
                    }
                    off += nq;
                    _convs[i] = L;
                }
                if (hasCls != 0)
                {
                    int oc = ReadI32(d, ref off);
                    int ic = ReadI32(d, ref off);
                    _clsW = new float[oc * ic];
                    for (int i = 0; i < oc * ic; i++) _clsW[i] = ReadF32(d, ref off);
                    _clsB = new float[oc];
                    for (int i = 0; i < oc; i++) _clsB[i] = ReadF32(d, ref off);
                }
                if (off != d.Length) throw new Exception("权重包长度对不上");
                _state = 1;
            }
            catch (Exception ex)
            {
                Log.Warn("口算模型加载失败: " + ex.Message);
            }
        }

        private static int ReadI32(byte[] d, ref int off)
        {
            int v = BitConverter.ToInt32(d, off); off += 4; return v;
        }
        private static float ReadF32(byte[] d, ref int off)
        {
            float v = BitConverter.ToSingle(d, off); off += 4; return v;
        }

        // ==================================================================
        // 前向（与 CtcNet.forward 同构；不安全代码被禁用（CS0227），全用托管循环）
        // ==================================================================

        /// <summary>一次前向：60×200 墨强图 → 25 步 × 17 类 logits。</summary>
        private static float[] Forward(float[] x)
        {
            int C = 1, H = ImgH, W = ImgW;
            float[] cur = x;
            for (int li = 0; li < _convs.Length; li++)
            {
                ConvLayer L = _convs[li];
                cur = ConvRelu(cur, C, H, W, L);
                // 池化位置与 torch 版一一对应：
                // conv0→pool2x2(60×200→30×100) conv1→pool2x2(→15×50)
                // conv2 无池化 conv3→pool(3,1)(→5×50) conv4→pool(5,1)(→1×50)
                if (li == 0 || li == 1)
                {
                    cur = Pool2(cur, L.Oc, H, W, out H, out W);
                }
                else if (li == 3)
                {
                    cur = PoolV(cur, L.Oc, H, W, 3, out H, out W);
                }
                else if (li == 4)
                {
                    cur = PoolV(cur, L.Oc, H, W, 5, out H, out W);
                }
                C = L.Oc;
            }
            // cur: (128, 1, 50)。50 列两两取大 → 25 时间步，再 1×1 分类层。
            float[] f = new float[C * TSteps];
            for (int c = 0; c < C; c++)
            {
                int row = c * W;               // H==1，行宽 = W(=50)
                for (int t = 0; t < TSteps; t++)
                {
                    float a = cur[row + 2 * t], b = cur[row + 2 * t + 1];
                    f[c * TSteps + t] = a > b ? a : b;
                }
            }
            float[] logits = new float[(NChar + 1) * TSteps];
            for (int cl = 0; cl <= NChar; cl++)
            {
                float bias = _clsB[cl];
                int wrow = cl * C;
                for (int t = 0; t < TSteps; t++)
                {
                    float acc = bias;
                    for (int c = 0; c < C; c++)
                        acc += _clsW[wrow + c] * f[c * TSteps + t];
                    logits[cl * TSteps + t] = acc;
                }
            }
            return logits;
        }

        /// <summary>padding=1、stride=1 卷积 + ReLU。输入输出都是 [C,H,W] 拉平。</summary>
        private static float[] ConvRelu(float[] inp, int C, int H, int W, ConvLayer L)
        {
            // 先补一圈 0（比在内核里判边界快，分支在热循环里最贵）
            int Hp = H + 2, Wp = W + 2;
            float[] pad = new float[C * Hp * Wp];
            for (int c = 0; c < C; c++)
            {
                int src = c * H * W, dst = c * Hp * Wp + Wp + 1;
                for (int y = 0; y < H; y++)
                    Array.Copy(inp, src + y * W, pad, dst + y * Wp, W);
            }
            int per = L.Ic * L.Kh * L.Kw;
            float[] outp = new float[L.Oc * H * W];
            for (int oc = 0; oc < L.Oc; oc++)
            {
                int orow = oc * H * W;
                int wbase = oc * per;
                for (int y = 0; y < H; y++)
                {
                    int prow = y * Wp;
                    int orowY = orow + y * W;
                    for (int xx = 0; xx < W; xx++)
                    {
                        float acc = L.B[oc];
                        for (int ic = 0; ic < C; ic++)
                        {
                            int ibase = ic * Hp * Wp + prow + xx;
                            int wbase2 = wbase + ic * L.Kh * L.Kw;
                            for (int ky = 0; ky < L.Kh; ky++)
                            {
                                int irow = ibase + ky * Wp;
                                int wrow = wbase2 + ky * L.Kw;
                                for (int kx = 0; kx < L.Kw; kx++)
                                    acc += pad[irow + kx] * L.W[wrow + kx];
                            }
                        }
                        outp[orowY + xx] = acc > 0 ? acc : 0;
                    }
                }
            }
            return outp;
        }

        /// <summary>2×2 max pool（stride 2）。</summary>
        private static float[] Pool2(float[] inp, int C, int H, int W, out int oH, out int oW)
        {
            oH = H / 2; oW = W / 2;
            float[] o = new float[C * oH * oW];
            for (int c = 0; c < C; c++)
            {
                int src = c * H * W, dst = c * oH * oW;
                for (int y = 0; y < oH; y++)
                {
                    int r0 = src + (2 * y) * W, r1 = r0 + W, dr = dst + y * oW;
                    for (int x = 0; x < oW; x++)
                    {
                        float a = inp[r0 + 2 * x], b = inp[r0 + 2 * x + 1];
                        float cc = inp[r1 + 2 * x], dd = inp[r1 + 2 * x + 1];
                        float m1 = a > b ? a : b, m2 = cc > dd ? cc : dd;
                        o[dr + x] = m1 > m2 ? m1 : m2;
                    }
                }
            }
            return o;
        }

        /// <summary>竖直方向 max pool（核 kv、stride kv），宽度不变。</summary>
        private static float[] PoolV(float[] inp, int C, int H, int W, int kv, out int oH, out int oW)
        {
            oH = H / kv; oW = W;
            float[] o = new float[C * oH * oW];
            for (int c = 0; c < C; c++)
            {
                int src = c * H * W, dst = c * oH * oW;
                for (int y = 0; y < oH; y++)
                {
                    int dr = dst + y * W;
                    for (int x = 0; x < W; x++)
                    {
                        float m = float.MinValue;
                        for (int k = 0; k < kv; k++)
                        {
                            float v = inp[src + (kv * y + k) * W + x];
                            if (v > m) m = v;
                        }
                        o[dr + x] = m;
                    }
                }
            }
            return o;
        }

        /// <summary>贪心 CTC 解码：logits → 字符串。</summary>
        private static string Decode(float[] logits)
        {
            char[] buf = new char[TSteps];
            int n = 0;
            int prev = 0;
            for (int t = 0; t < TSteps; t++)
            {
                // softmax 前减最大值防溢出（只关心 argmax，但保持与 Python 同式）
                float mx = float.MinValue;
                for (int c = 0; c <= NChar; c++)
                {
                    float v = logits[c * TSteps + t];
                    if (v > mx) mx = v;
                }
                int best = 0; float bestV = -1;
                double sum = 0;
                for (int c = 0; c <= NChar; c++)
                {
                    double p = Math.Exp(logits[c * TSteps + t] - mx);
                    sum += p;
                    if (p > bestV) { bestV = (float)p; best = c; }
                }
                if (best != prev && best != 0)
                    buf[n++] = Chars[best - 1];
                prev = best;
            }
            return new string(buf, 0, n);
        }

        /// <summary>
        /// 算式合法性 + 求答案。与 Python parse_pred 同构：
        /// 一位或两位数、四则运算符、一位或两位数、可选 '='、可选 '?'；
        /// 除法必须整除且除数非 0；答案绝对值最多 4 位（题目里最大 23×5=115）。
        /// 返回 false = 这串不是一个能用的算式。
        /// </summary>
        internal static bool ParseExpr(string s, out int answer)
        {
            answer = 0;
            if (s == null) return false;
            int i = 0, n = s.Length;
            int a = ReadNum(s, ref i, n);
            if (i >= n) return false;
            char op = s[i]; i++;
            if (op != '+' && op != '-' && op != '*' && op != '/') return false;
            int b = ReadNum(s, ref i, n);
            if (i < n && s[i] == '=') i++;
            if (i < n && s[i] == '?') i++;
            if (i != n) return false;
            if (a < 0 || b < 0) return false;
            int r;
            if (op == '+') r = a + b;
            else if (op == '-') r = a - b;
            else if (op == '*') r = a * b;
            else
            {
                if (b == 0 || a % b != 0) return false;
                r = a / b;
            }
            int digits = (r < 0 ? -r : r).ToString().Length;
            if (digits > 4) return false;
            answer = r;
            return true;
        }

        private static int ReadNum(string s, ref int i, int n)
        {
            int v = -1, len = 0;
            while (i < n && len < 2 && s[i] >= '0' && s[i] <= '9')
            {
                v = (v < 0 ? 0 : v * 10) + (s[i] - '0');
                i++; len++;
            }
            return v;   // -1 = 一个数字都没有
        }

        /// <summary>平移输入图（越界补 0），与 Python shift 同构。</summary>
        private static float[] ShiftInput(float[] x, int dy, int dx)
        {
            float[] o = new float[ImgH * ImgW];
            int y0d = Math.Max(0, dy), y1d = Math.Min(ImgH, ImgH + dy);
            int x0d = Math.Max(0, dx), x1d = Math.Min(ImgW, ImgW + dx);
            int sy = Math.Max(0, -dy), sx = Math.Max(0, -dx);
            for (int y = y0d; y < y1d; y++)
            {
                int src = (sy + y - y0d) * ImgW + sx;
                int dst = y * ImgW + x0d;
                Array.Copy(x, src, o, dst, x1d - x0d);
            }
            return o;
        }

        // ==================================================================
        // 入口
        // ==================================================================

        /// <summary>
        /// 识别一张 PNG。返回 false = 不是口算题型（尺寸不是 200×60），上层走老的
        /// 4 位字符引擎；true = 已识别（看 res.Answer / res.Agree）。
        /// </summary>
        public static bool TryRecognizePng(byte[] png, out ArithResult res)
        {
            res = new ArithResult();
            if (png == null || png.Length == 0) { res.Error = "没有图片数据"; return false; }
            try
            {
                using (MemoryStream ms = new MemoryStream(png))
                using (Bitmap b = new Bitmap(ms))
                {
                    if (b.Width != ImgW || b.Height != ImgH) return false;   // 不是口算题
                    res = RecognizeBitmap(b);
                    return true;
                }
            }
            catch (Exception ex)
            {
                res.Error = "图片解码失败: " + ex.Message;
                return true;    // 解码失败但确实是想当口算处理（异常时 Answer 为空=不提交）
            }
        }

        /// <summary>对 200×60 位图做完整识别（5 视角并行）。</summary>
        internal static ArithResult RecognizeBitmap(Bitmap src)
        {
            ArithResult res = new ArithResult();
            Load();
            if (_state != 1) { res.Error = "模型未加载"; return res; }

            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            float[] ink = InkStrength(src);
            if (ink == null) { res.Error = "取像素失败"; return res; }

            int[] ans = new int[5];
            bool[] ok = new bool[5];
            // 5 个视角并行（每个 ~2 亿乘加，单跑要秒级；并行后亚秒）
            // Parallel 在 .NET 4 自带，不引外部依赖。
            Parallel.For(0, 5, delegate(int v)
            {
                float[] xv = ShiftInput(ink, ShiftDy[v], ShiftDx[v]);
                float[] logits = Forward(xv);
                string s = Decode(logits);
                res.Views[v] = s;
                int a;
                if (ParseExpr(s, out a)) { ans[v] = a; ok[v] = true; }
            });

            // 投票：非空答案里取众数；一致率 = 众数票数 / 5（分母含算不出的视角）
            for (int v = 0; v < 5; v++)
                if (ok[v]) res.ParsedViews++;
            int best = 0, bestCount = 0;
            for (int v = 0; v < 5; v++)
            {
                if (!ok[v]) continue;
                int c = 0;
                for (int u = 0; u < 5; u++)
                    if (ok[u] && ans[u] == ans[v]) c++;
                if (c > bestCount) { bestCount = c; best = ans[v]; }
            }
            if (bestCount > 0)
            {
                res.Answer = best.ToString();
                res.Agree = bestCount / 5.0;
            }
            res.ElapsedMs = (System.Diagnostics.Stopwatch.GetTimestamp() - t0)
                            * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            return res;
        }

        /// <summary>
        /// Bitmap → 墨强灰度 float[60*200]：lum=(r+g+b)/3，x=clamp((235-lum)/120,0,1)。
        /// 与 Python real_image_x 完全同式 —— 预处理错一点，模型就全错。
        /// </summary>
        private static float[] InkStrength(Bitmap src)
        {
            try
            {
                Bitmap work = src;
                bool cloned = false;
                if (src.PixelFormat != PixelFormat.Format24bppRgb)
                {
                    work = src.Clone(new Rectangle(0, 0, src.Width, src.Height),
                                     PixelFormat.Format24bppRgb);
                    cloned = true;
                }
                float[] x = new float[ImgH * ImgW];
                BitmapData bd = work.LockBits(
                    new Rectangle(0, 0, ImgW, ImgH),
                    ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
                try
                {
                    int stride = bd.Stride;
                    byte[] rowBuf = new byte[ImgW * 3];
                    for (int y = 0; y < ImgH; y++)
                    {
                        IntPtr row = (IntPtr)((long)bd.Scan0 + y * stride);
                        // 逐像素 Marshal 读太慢，直接拷一行再解
                        System.Runtime.InteropServices.Marshal.Copy(row, rowBuf, 0, ImgW * 3);
                        int dr = y * ImgW;
                        for (int xx = 0; xx < ImgW; xx++)
                        {
                            // 24bpp 是 BGR
                            float lum = (rowBuf[xx * 3] + rowBuf[xx * 3 + 1] + rowBuf[xx * 3 + 2]) / 3f;
                            float v = (235f - lum) / 120f;
                            x[dr + xx] = v < 0 ? 0 : (v > 1 ? 1 : v);
                        }
                    }
                }
                finally
                {
                    work.UnlockBits(bd);
                    if (cloned) work.Dispose();
                }
                return x;
            }
            catch (Exception ex)
            {
                Log.Warn("口算图取像素失败: " + ex.Message);
                return null;
            }
        }
    }
}
