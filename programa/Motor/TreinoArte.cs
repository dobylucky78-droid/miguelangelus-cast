// (0.1.33) 🎓 Treinamento online: o selo do MiguelAngelus Cast (no estilo do selo do Clara Studio) e o cartão com o
// brasão e o logo da Pascom (os mesmos da capa), desenhados em PNG na pasta de dados para entrar como camada.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;

namespace MiguelAngelusCast.Motor
{
    public static class TreinoArte
    {
        static GraphicsPath Arredondado(RectangleF r, float raio)
        {
            var p = new GraphicsPath(); float d = raio * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure(); return p;
        }

        // pílula escura com o ícone, "Miguel" dourado, "Angelus" branco e "Cast" vermelho em itálico (como no topo do programa)
        public static string Selo()
        {

            const int A = 150;              // desenhado grande: a camada só reduz
            int L;                          // a largura sai do texto (Miguel + Angelus + Cast)
            using (var t0 = new Bitmap(1, 1)) using (var g0 = Graphics.FromImage(t0))
            using (var f0 = new Font("Segoe UI", 50, FontStyle.Bold, GraphicsUnit.Pixel)) using (var fi0 = new Font("Segoe UI", 50, FontStyle.Bold | FontStyle.Italic, GraphicsUnit.Pixel))
            using (var sf0 = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                g0.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                L = (int)Math.Ceiling(152 + g0.MeasureString("MiguelAngelus", f0, 2000, sf0).Width + 12 + g0.MeasureString("Cast", fi0, 2000, sf0).Width + 44);
            }
            using var b = new Bitmap(L, A, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(b))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit; g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                using (var c = Arredondado(new RectangleF(4, 4, L - 8, A - 8), 44))
                {
                    using (var br = new SolidBrush(Color.FromArgb(210, 15, 20, 32))) g.FillPath(br, c);
                    using (var pen = new Pen(Color.FromArgb(150, 212, 169, 58), 3)) g.DrawPath(pen, c);
                }
                var ic = Path.Combine(Program.Pasta, "web", "img", "icone-192.png");
                if (File.Exists(ic)) using (var i = Image.FromFile(ic)) g.DrawImage(i, 24, 19, 112, 112);
                using var f = new Font("Segoe UI", 50, FontStyle.Bold, GraphicsUnit.Pixel);
                using var fc = new Font("Segoe UI", 50, FontStyle.Bold | FontStyle.Italic, GraphicsUnit.Pixel);
                using var sf = (StringFormat)StringFormat.GenericTypographic.Clone();
                float x = 152, y = 40;
                void Parte(string s, Font fo, Color cor) { using var br = new SolidBrush(cor); g.DrawString(s, fo, br, x, y, sf); x += g.MeasureString(s, fo, 1000, sf).Width; }
                Parte("Miguel", f, Color.FromArgb(240, 196, 76));
                Parte("Angelus", f, Color.FromArgb(242, 244, 248));
                x += 12; Parte("Cast", fc, Color.FromArgb(232, 76, 61));
            }
            return Gravar(b, "treino-selo");
        }

        // cartão branco com o brasão e o logo da Pascom lado a lado (os da capa); null se a capa não tem nenhum
        public static string Logo(string m1, string m2)
        {
            var imgs = new List<Image>();
            try
            {
                foreach (var m in new[] { m1, m2 })
                    if (!string.IsNullOrWhiteSpace(m) && File.Exists(m)) try { imgs.Add(Image.FromFile(m)); } catch { }
                if (imgs.Count == 0) return null;
                const int A = 200, pad = 22, gap = 20, alt = A - 2 * pad;
                var larg = new List<int>(); foreach (var i in imgs) larg.Add((int)Math.Round(alt * (double)i.Width / Math.Max(1, i.Height)));
                int L = pad * 2 + gap * (imgs.Count - 1); foreach (var w in larg) L += w;
                using var b = new Bitmap(L, A, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(b))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias; g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    using (var c = Arredondado(new RectangleF(2, 2, L - 4, A - 4), 34))
                    using (var br = new SolidBrush(Color.FromArgb(240, 255, 255, 255))) g.FillPath(br, c);
                    int x = pad;
                    for (int k = 0; k < imgs.Count; k++) { g.DrawImage(imgs[k], x, pad, larg[k], alt); x += larg[k] + gap; }
                }
                return Gravar(b, "treino-logo");
            }
            finally { foreach (var i in imgs) i.Dispose(); }
        }

        // o nome leva um resumo do conteúdo: o Cast guarda as imagens já abertas pelo caminho, então um desenho novo
        // precisa de um nome novo; os de antes vão embora
        static string Gravar(Bitmap b, string nome)
        {
            using var ms = new MemoryStream(); b.Save(ms, ImageFormat.Png);
            var bytes = ms.ToArray();
            var resumo = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(bytes)).Substring(0, 8).ToLowerInvariant();
            var arq = Path.Combine(Program.PastaDados, nome + "-" + resumo + ".png");
            if (!File.Exists(arq)) File.WriteAllBytes(arq, bytes);
            foreach (var velho in Directory.GetFiles(Program.PastaDados, nome + "*.png"))
                if (!string.Equals(velho, arq, StringComparison.OrdinalIgnoreCase)) try { File.Delete(velho); } catch { }
            return arq;
        }
    }
}