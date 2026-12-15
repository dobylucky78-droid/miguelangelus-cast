// (0.1.33) 🌄 Fundo atrás de mim: recorta a pessoa da câmera e põe um fundo por trás (sala desfocada, cor ou imagem).
// Spec: "recorte:<fundo>|<câmera>"  fundo = "desfoque" | "cor:#rrggbb" | "imagem:C:\...";  câmera = a spec da câmera ("webcam:…", "ndi:…").
// A câmera é a mesma fonte da mesa (não abre a câmera de novo). O recorte é o PP-HumanSeg do OpenCV Zoo (Apache 2.0),
// 192×192, numa linha à parte com ONNX Runtime; a imagem sai em 960×540 (a camada do canto é bem menor que isso).
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace MiguelAngelusCast.Motor
{
    public sealed class FonteRecorte : Fonte
    {
        const int L = 960, A = 540, M = 192;
        public const string Modelo = "human_segmentation_pphumanseg_2023mar.onnx";
        readonly string fundo, cam;
        readonly Func<string, (Fonte f, Imagem img)> ler;
        readonly Imagem saida = new Imagem(L, A), pequena = new Imagem(L, A);
        readonly byte[] fundoPx = new byte[L * A * 4];          // cor ou imagem (BGRA)
        readonly byte[] desfocado = new byte[L * A * 4];        // a própria sala, desfocada
        readonly float[] masc = new float[M * M];               // chance de ser pessoa (suavizada no tempo)
        readonly float[] alfa = new float[L * A];
        readonly float[] entrada = new float[3 * M * M];
        readonly object trava = new object();
        readonly AutoResetEvent sinal = new AutoResetEvent(false);
        readonly Thread linha;
        volatile bool parar; bool ocupado, temMasc; long seqMasc, seqAlfa = -1, ultimaCam = -1;

        static InferenceSession sessao; static string nomeEntrada, erroSessao; static readonly object travaS = new object();

        public FonteRecorte(string spec, Func<string, (Fonte f, Imagem img)> ler)
        {
            Spec = spec; this.ler = ler;
            var r = spec.Substring(8); int i = r.IndexOf('|');
            fundo = i < 0 ? "desfoque" : r.Substring(0, i); cam = i < 0 ? r : r.Substring(i + 1);
            Estado = "abrindo";
            PrepararFundo();
            linha = new Thread(Laco) { IsBackground = true, Name = "recorte", Priority = ThreadPriority.BelowNormal };
            linha.Start();
        }

        public override Imagem Atual()
        {
            var (fc, img) = ler(cam);
            if (fc == null || fc.Estado != "ok" || img == null || img.L < 16) { Estado = fc?.Estado ?? "sem câmera"; return saida; }
            if (fc.Seq != ultimaCam)
            {
                ultimaCam = fc.Seq;
                Reduzir(img, pequena);
                lock (trava)
                {
                    if (!ocupado)
                    {
                        Entrada(pequena);
                        ocupado = true; sinal.Set();
                    }
                }
                if (fundo == "desfoque") Desfocar(pequena, desfocado);
                Compor();
                Seq++;
            }
            Estado = erroSessao != null ? erroSessao : "ok";
            return saida;
        }

        // ---------- câmera reduzida (cobre 960×540, cortando as sobras) ----------
        static void Reduzir(Imagem o, Imagem d)
        {
            double s = Math.Max((double)L / o.L, (double)A / o.A);
            double ox = (o.L - L / s) / 2, oy = (o.A - A / s) / 2;
            var xs = new int[L]; for (int x = 0; x < L; x++) xs[x] = Math.Clamp((int)(ox + (x + .5) / s), 0, o.L - 1) * 4;
            var sp = o.Px; var dp = d.Px; int ol = o.L * 4;
            System.Threading.Tasks.Parallel.For(0, A, y =>
            {
                int sy = Math.Clamp((int)(oy + (y + .5) / s), 0, o.A - 1) * ol, di = y * L * 4;
                for (int x = 0; x < L; x++) { int si = sy + xs[x]; dp[di] = sp[si]; dp[di + 1] = sp[si + 1]; dp[di + 2] = sp[si + 2]; dp[di + 3] = 255; di += 4; }
            });
        }

        // entrada do modelo: 192×192, RGB, (x/255 − 0,5)/0,5, planos separados
        void Entrada(Imagem p)
        {
            int n = M * M;
            for (int y = 0; y < M; y++)
            {
                int sy = Math.Min(A - 1, (int)((y + .5) * A / M)) * L * 4;
                for (int x = 0; x < M; x++)
                {
                    int si = sy + Math.Min(L - 1, (int)((x + .5) * L / M)) * 4, i = y * M + x;
                    entrada[i] = p.Px[si + 2] / 127.5f - 1; entrada[n + i] = p.Px[si + 1] / 127.5f - 1; entrada[2 * n + i] = p.Px[si] / 127.5f - 1;
                }
            }
        }

        void Laco()
        {
            var t = new DenseTensor<float>(new[] { 1, 3, M, M });
            var novo = new float[M * M];
            while (!parar)
            {
                sinal.WaitOne(500);
                if (parar) break;
                bool tem; lock (trava) tem = ocupado;
                if (!tem) continue;
                try
                {
                    var s = Sessao();
                    if (s == null) { lock (trava) ocupado = false; Thread.Sleep(1000); continue; }
                    entrada.AsSpan().CopyTo(t.Buffer.Span);
                    using var res = s.Run(new[] { NamedOnnxValue.CreateFromTensor(nomeEntrada, t) });
                    var o = res.First().AsTensor<float>().ToArray();
                    int n = M * M;
                    // o modelo devolve 2 planos (fundo, pessoa): probabilidades (somam 1) ou notas soltas
                    bool prob = Math.Abs(o[0] + o[n] - 1) < .02f && Math.Abs(o[n / 2] + o[n + n / 2] - 1) < .02f;
                    for (int i = 0; i < n; i++) novo[i] = prob ? o[n + i] : 1f / (1f + MathF.Exp(o[i] - o[n + i]));
                    lock (trava)
                    {
                        for (int i = 0; i < n; i++) masc[i] = temMasc ? masc[i] * .45f + novo[i] * .55f : novo[i];   // menos tremido
                        temMasc = true; seqMasc++; ocupado = false;
                    }
                }
                catch (Exception e) { Registro.Erro("recorte", e); erroSessao = "erro no recorte"; lock (trava) ocupado = false; Thread.Sleep(2000); }
            }
        }

        static InferenceSession Sessao()
        {
            lock (travaS)
            {
                if (sessao != null || erroSessao != null) return sessao;
                var arq = Path.Combine(Program.Pasta, "modelos", Modelo);
                if (!File.Exists(arq)) { erroSessao = "falta o modelo do recorte"; return null; }
                var o = new SessionOptions { IntraOpNumThreads = 2, InterOpNumThreads = 1, ExecutionMode = ExecutionMode.ORT_SEQUENTIAL, GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
                sessao = new InferenceSession(arq, o);
                nomeEntrada = sessao.InputMetadata.Keys.First();
                Registro.Info("recorte: modelo aberto (" + nomeEntrada + ")");
                return sessao;
            }
        }

        // ---------- mistura: pessoa por cima do fundo ----------
        void Compor()
        {
            bool temM; lock (trava) { temM = temMasc; if (temM && seqMasc != seqAlfa) { AmpliarMascara(); seqAlfa = seqMasc; } }
            var c = pequena.Px; var f = fundo == "desfoque" ? desfocado : fundoPx; var d = saida.Px;
            if (!temM) { Buffer.BlockCopy(c, 0, d, 0, d.Length); return; }      // o modelo ainda está abrindo: a câmera como está
            System.Threading.Tasks.Parallel.For(0, A, y =>
            {
                int i = y * L, b = i * 4;
                for (int x = 0; x < L; x++, i++, b += 4)
                {
                    float a = alfa[i], na = 1 - a;
                    d[b] = (byte)(c[b] * a + f[b] * na); d[b + 1] = (byte)(c[b + 1] * a + f[b + 1] * na); d[b + 2] = (byte)(c[b + 2] * a + f[b + 2] * na); d[b + 3] = 255;
                }
            });
        }
        // 192×192 → 960×540 (bilinear) e borda macia (smoothstep entre 0,35 e 0,65)
        void AmpliarMascara()
        {
            System.Threading.Tasks.Parallel.For(0, A, y =>
            {
                float fy = (y + .5f) * M / A - .5f; int y0 = Math.Clamp((int)MathF.Floor(fy), 0, M - 1), y1 = Math.Min(M - 1, y0 + 1); float ty = Math.Clamp(fy - y0, 0, 1);
                for (int x = 0; x < L; x++)
                {
                    float fx = (x + .5f) * M / L - .5f; int x0 = Math.Clamp((int)MathF.Floor(fx), 0, M - 1), x1 = Math.Min(M - 1, x0 + 1); float tx = Math.Clamp(fx - x0, 0, 1);
                    float v = (masc[y0 * M + x0] * (1 - tx) + masc[y0 * M + x1] * tx) * (1 - ty) + (masc[y1 * M + x0] * (1 - tx) + masc[y1 * M + x1] * tx) * ty;
                    float k = Math.Clamp((v - .35f) / .3f, 0, 1);
                    alfa[y * L + x] = k * k * (3 - 2 * k);
                }
            });
        }

        // ---------- fundos ----------
        // sala desfocada: reduz 8×, borra (3 passadas de caixa) e amplia de volta
        static void Desfocar(Imagem p, byte[] d)
        {
            const int f = 8, l = L / f, a = A / f;
            var pq = new float[l * a * 3];
            for (int y = 0; y < a; y++) for (int x = 0; x < l; x++)
            {
                float b = 0, g = 0, r = 0;
                for (int yy = 0; yy < f; yy += 2) for (int xx = 0; xx < f; xx += 2) { int s = ((y * f + yy) * L + x * f + xx) * 4; b += p.Px[s]; g += p.Px[s + 1]; r += p.Px[s + 2]; }
                int i = (y * l + x) * 3; pq[i] = b / 16; pq[i + 1] = g / 16; pq[i + 2] = r / 16;
            }
            var tmp = new float[pq.Length];
            for (int vez = 0; vez < 3; vez++) { Caixa(pq, tmp, l, a, 3, true); Caixa(tmp, pq, l, a, 3, false); }
            System.Threading.Tasks.Parallel.For(0, A, y =>
            {
                float fy = (y + .5f) / f - .5f; int y0 = Math.Clamp((int)MathF.Floor(fy), 0, a - 1), y1 = Math.Min(a - 1, y0 + 1); float ty = Math.Clamp(fy - y0, 0, 1);
                for (int x = 0; x < L; x++)
                {
                    float fx = (x + .5f) / f - .5f; int x0 = Math.Clamp((int)MathF.Floor(fx), 0, l - 1), x1 = Math.Min(l - 1, x0 + 1); float tx = Math.Clamp(fx - x0, 0, 1);
                    int o = (y * L + x) * 4;
                    for (int c = 0; c < 3; c++)
                        d[o + c] = (byte)((pq[(y0 * l + x0) * 3 + c] * (1 - tx) + pq[(y0 * l + x1) * 3 + c] * tx) * (1 - ty) + (pq[(y1 * l + x0) * 3 + c] * (1 - tx) + pq[(y1 * l + x1) * 3 + c] * tx) * ty);
                    d[o + 3] = 255;
                }
            });
        }
        static void Caixa(float[] s, float[] d, int l, int a, int r, bool horiz)
        {
            for (int y = 0; y < a; y++) for (int x = 0; x < l; x++)
            {
                float b = 0, g = 0, rr = 0; int n = 0;
                for (int k = -r; k <= r; k++)
                {
                    int xx = horiz ? Math.Clamp(x + k, 0, l - 1) : x, yy = horiz ? y : Math.Clamp(y + k, 0, a - 1);
                    int i = (yy * l + xx) * 3; b += s[i]; g += s[i + 1]; rr += s[i + 2]; n++;
                }
                int o = (y * l + x) * 3; d[o] = b / n; d[o + 1] = g / n; d[o + 2] = rr / n;
            }
        }

        void PrepararFundo()
        {
            try
            {
                using var bmp = new Bitmap(L, A, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    if (fundo.StartsWith("cor:")) { var c = ColorTranslator.FromHtml(fundo.Substring(4)); g.Clear(c); }
                    else if (fundo.StartsWith("imagem:") && File.Exists(fundo.Substring(7)))
                    {
                        using var im = Image.FromFile(fundo.Substring(7));
                        double s = Math.Max((double)L / im.Width, (double)A / im.Height);
                        int w = (int)Math.Ceiling(im.Width * s), h = (int)Math.Ceiling(im.Height * s);
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.DrawImage(im, (L - w) / 2, (A - h) / 2, w, h);
                    }
                    else g.Clear(Color.FromArgb(0x5a, 0x15, 0x20));
                }
                var bd = bmp.LockBits(new Rectangle(0, 0, L, A), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try { Marshal.Copy(bd.Scan0, fundoPx, 0, fundoPx.Length); } finally { bmp.UnlockBits(bd); }
            }
            catch (Exception e) { Registro.Erro("fundo do recorte", e); }
        }

        public override void Dispose() { parar = true; sinal.Set(); }
    }
}