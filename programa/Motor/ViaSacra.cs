// (0.1.33) MAT-0054: Via Sacra. As 14 estações (só os títulos tradicionais; as meditações da paróquia vão pelo roteiro),
// a estação atual (0 = nenhuma na tela) e duas fontes para pôr por cima das cenas:
//   "estacao:tarja"  → faixa embaixo: número da estação, título e "3 de 14"
//   "estacao:imagem" → a pintura da estação, tirada do Banco de imagens (coleção "Via Sacra", arquivos "01 …", "02 …")
// Avança pelo painel do Ao vivo, pelo Stream Dock/atalho (/botao estacao ir=proxima) e pelo celular.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MiguelAngelusCast.Motor
{
    public static class ViaSacra
    {
        public static readonly string[] Titulos =
        {
            "Jesus é condenado à morte", "Jesus carrega a cruz", "Jesus cai pela primeira vez", "Jesus encontra sua Mãe",
            "Simão Cirineu ajuda Jesus a carregar a cruz", "Verônica enxuga o rosto de Jesus", "Jesus cai pela segunda vez",
            "Jesus consola as mulheres de Jerusalém", "Jesus cai pela terceira vez", "Jesus é despojado de suas vestes",
            "Jesus é pregado na cruz", "Jesus morre na cruz", "Jesus é descido da cruz", "Jesus é sepultado", "Jesus ressuscita"
        };
        public const string Colecao = "Via Sacra";
        sealed class Est { public int Atual { get; set; } public bool Ressurreicao { get; set; } = true; }
        static readonly string arquivo = Path.Combine(Program.PastaDados, "viasacra.json");
        static readonly Est est = Ler();
        static volatile int versao = 1;
        public static int Versao => versao;
        public static event Action Mudou;

        static Est Ler() { try { if (File.Exists(arquivo)) return JsonSerializer.Deserialize<Est>(File.ReadAllText(arquivo)) ?? new Est(); } catch { } return new Est(); }
        static void Gravar()
        {
            versao++;
            try { File.WriteAllText(arquivo, JsonSerializer.Serialize(est)); } catch (Exception e) { Registro.Erro("gravar viasacra.json", e); }
            try { Mudou?.Invoke(); } catch (Exception e) { Registro.Erro("via sacra: aviso", e); }
        }

        public static int Atual => est.Atual;
        public static bool ComRessurreicao => est.Ressurreicao;
        public static int Total => est.Ressurreicao ? 15 : 14;
        public static void Ir(int n) { n = Math.Clamp(n, 0, Total); if (n == est.Atual) return; est.Atual = n; Registro.Info("Via Sacra: " + (n == 0 ? "tarja escondida" : Rotulo(n))); Gravar(); }
        public static void Proxima() => Ir(Math.Min(est.Atual + 1, Total));
        public static void Anterior() => Ir(Math.Max(est.Atual - 1, 0));
        public static void Esconder() => Ir(0);
        public static void DefinirRessurreicao(bool sim) { est.Ressurreicao = sim; if (est.Atual > Total) est.Atual = Total; Gravar(); }

        public static string Rotulo(int n) => n == 15 ? "Ressurreição" : n + "ª Estação";
        public static string Titulo(int n) => n >= 1 && n <= Titulos.Length ? Titulos[n - 1] : "";
        static readonly string[] romanos = { "", "I", "II", "III", "IV", "V", "VI", "VII", "VIII", "IX", "X", "XI", "XII", "XIII", "XIV", "✝" };
        public static string Romano(int n) => n >= 0 && n < romanos.Length ? romanos[n] : n.ToString();

        /// <summary>A pintura da estação no Banco de imagens: o primeiro arquivo cujo nome começa pelo número ("01 - …", "1 …").</summary>
        public static string Imagem(int n)
        {
            if (n <= 0) return null;
            var pasta = Banco.PastaColecao(Colecao);
            if (!Directory.Exists(pasta)) return null;
            var re = new Regex(@"^0*" + n + @"(\D|$)");
            return Directory.EnumerateFiles(pasta).Where(f => Banco.EhImagem(f)).OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault(f => re.IsMatch(Path.GetFileNameWithoutExtension(f)));
        }

        public static object Info() => new
        {
            tipo = "viasacra", atual = est.Atual, total = Total, ressurreicao = est.Ressurreicao,
            estacoes = Enumerable.Range(1, Total).Select(n => new { n, rotulo = Rotulo(n), titulo = Titulo(n), romano = Romano(n), imagem = Imagem(n) != null })
        };
    }

    // A tarja e a imagem da estação, por cima das cenas (fundo transparente). Redesenha só quando a estação muda.
    public sealed class FonteEstacao : Fonte
    {
        readonly string qual; readonly Imagem img = new Imagem(16, 9); int desenhada = -1;
        public FonteEstacao(string qual) { this.qual = qual; Spec = "estacao:" + qual; Estado = "ok"; img.TemAlfa = true; }

        public override Imagem Atual()
        {
            if (desenhada == ViaSacra.Versao) return img;
            desenhada = ViaSacra.Versao;
            try
            {
                using var bmp = qual == "imagem" ? Pintura(ViaSacra.Atual) : Tarja(ViaSacra.Atual);
                FonteImagem.Carregar(bmp, img); img.TemAlfa = true; Seq++;
            }
            catch (Exception e) { Registro.Erro("via sacra: desenhar " + qual, e); }
            return img;
        }

        // 1920×220: faixa vermelho-escura com fio dourado, o número romano num círculo, "3ª Estação", o título e "3 de 14"
        public static Bitmap Tarja(int n)
        {
            const int L = 1920, A = 220;
            var bmp = new Bitmap(L, A, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(bmp);
            g.Clear(Color.Transparent);
            if (n <= 0) return bmp;
            g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.AntiAlias;
            bool ress = n == 15;
            Color c0 = ress ? Color.FromArgb(235, 250, 244, 228) : Color.FromArgb(232, 92, 16, 26), c1 = ress ? Color.FromArgb(235, 236, 222, 190) : Color.FromArgb(232, 48, 8, 16);
            Color ouro = ress ? Color.FromArgb(160, 122, 40) : Color.FromArgb(232, 196, 120), tinta = ress ? Color.FromArgb(58, 46, 22) : Color.FromArgb(252, 244, 232);
            var faixa = new Rectangle(0, 50, L, 150);
            using (var sombra = new SolidBrush(Color.FromArgb(60, 0, 0, 0))) g.FillRectangle(sombra, faixa.X, faixa.Y + 6, faixa.Width, faixa.Height);
            using (var lg = new LinearGradientBrush(faixa, c0, c1, 0f)) g.FillRectangle(lg, faixa);
            using (var fio = new Pen(ouro, 3)) { g.DrawLine(fio, 0, faixa.Top + 1, L, faixa.Top + 1); g.DrawLine(fio, 0, faixa.Bottom - 2, L, faixa.Bottom - 2); }
            // círculo com o número romano, saindo um pouco para cima da faixa
            var circ = new RectangleF(70, 20, 190, 190);
            using (var bc = new SolidBrush(ress ? Color.FromArgb(255, 252, 246) : Color.FromArgb(110, 18, 30))) g.FillEllipse(bc, circ);
            using (var pc = new Pen(ouro, 5)) g.DrawEllipse(pc, circ);
            var sfc = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            var rom = ViaSacra.Romano(n);
            using (var fr = new Font("Georgia", rom.Length > 3 ? 52 : 66, FontStyle.Bold, GraphicsUnit.Pixel)) using (var br = new SolidBrush(ouro)) g.DrawString(rom, fr, br, circ, sfc);
            // textos
            float x = 300;
            using (var fs = new Font("Segoe UI", 30, FontStyle.Bold, GraphicsUnit.Pixel)) using (var bs = new SolidBrush(ouro))
                g.DrawString(ViaSacra.Rotulo(n).ToUpperInvariant(), fs, bs, x, 66);
            var titulo = ViaSacra.Titulo(n); float tam = 58;
            Font ft = new Font("Georgia", tam, FontStyle.Regular, GraphicsUnit.Pixel);
            while (g.MeasureString(titulo, ft).Width > L - x - 300 && tam > 34) { ft.Dispose(); tam -= 2; ft = new Font("Georgia", tam, FontStyle.Regular, GraphicsUnit.Pixel); }
            using (ft) using (var bt = new SolidBrush(tinta)) g.DrawString(titulo, ft, bt, x - 4, 108 + (58 - tam) / 2);
            // "3 de 14"
            if (!ress)
                using (var fc = new Font("Segoe UI", 30, FontStyle.Regular, GraphicsUnit.Pixel)) using (var bc2 = new SolidBrush(Color.FromArgb(200, tinta)))
                {
                    var t = n + " de 14"; var w = g.MeasureString(t, fc).Width;
                    g.DrawString(t, fc, bc2, L - 70 - w, 66);
                }
            return bmp;
        }

        // 900×1200: a pintura da estação com moldura dourada; sem imagem no banco, fica transparente
        public static Bitmap Pintura(int n)
        {
            const int L = 900, A = 1200;
            var bmp = new Bitmap(L, A, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(bmp);
            g.Clear(Color.Transparent);
            var arq = ViaSacra.Imagem(n);
            if (arq == null) return bmp;
            g.SmoothingMode = SmoothingMode.AntiAlias; g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            using var foto = new Bitmap(arq);
            var r = new RectangleF(24, 24, L - 48, A - 48);
            float esc = Math.Max(r.Width / foto.Width, r.Height / foto.Height), w = foto.Width * esc, h = foto.Height * esc;
            var st = g.Save(); g.SetClip(r);
            g.DrawImage(foto, r.X + (r.Width - w) / 2, r.Y + (r.Height - h) / 2, w, h);
            g.Restore(st);
            using (var p1 = new Pen(Color.FromArgb(232, 196, 120), 10)) g.DrawRectangle(p1, 12, 12, L - 24, A - 24);
            using (var p2 = new Pen(Color.FromArgb(140, 92, 16, 26), 4)) g.DrawRectangle(p2, 26, 26, L - 52, A - 52);
            return bmp;
        }
    }
}
