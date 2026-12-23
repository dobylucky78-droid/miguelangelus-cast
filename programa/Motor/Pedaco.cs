// (0.1.40, backlog 32b) Um pedaço de outra fonte: "pedaco:x,y,l,a|<spec>" (frações de 0 a 1). Feito para os convidados de
// longe do 🎙 Podcast: a reunião (Meet/Teams/Zoom) aberta numa janela mostra todos lado a lado ou em grade; cada pessoa do
// podcast pega o seu quadrinho dessa janela (metade esquerda, ¼ de cima à direita…). A fonte de dentro é a mesma da mesa
// (a janela é capturada uma vez só, mesmo com 3 pessoas usando pedaços dela).
using System;
using System.Globalization;

namespace MiguelAngelusCast.Motor
{
    public sealed class FontePedaco : Fonte
    {
        readonly string dentro; readonly float x, y, l, a;
        readonly Func<string, (Fonte f, Imagem img)> ler;
        readonly Imagem saida = new Imagem(16, 9);
        long ultima = -1;

        public static string Montar(string pedaco, string spec) => string.IsNullOrWhiteSpace(pedaco) || string.IsNullOrWhiteSpace(spec) ? spec : "pedaco:" + pedaco.Trim() + "|" + spec;
        public static string Dentro(string spec) => spec != null && spec.StartsWith("pedaco:") && spec.Contains('|') ? spec.Substring(spec.IndexOf('|') + 1) : spec;

        public FontePedaco(string spec, Func<string, (Fonte f, Imagem img)> ler)
        {
            Spec = spec; this.ler = ler;
            var r = spec.Substring(7); int i = r.IndexOf('|');
            dentro = i < 0 ? "barras" : r.Substring(i + 1);
            var n = (i < 0 ? "" : r.Substring(0, i)).Split(',');
            float N(int k, float p) => k < n.Length && float.TryParse(n[k], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? Math.Clamp(v, 0f, 1f) : p;
            x = N(0, 0); y = N(1, 0); l = Math.Max(.02f, N(2, 1)); a = Math.Max(.02f, N(3, 1));
            if (x + l > 1) l = 1 - x; if (y + a > 1) a = 1 - y;
            Estado = "abrindo";
        }

        public override Imagem Atual()
        {
            var (fc, img) = ler(dentro);
            if (fc == null || img == null || img.L < 4 || img.A < 4) { Estado = fc?.Estado ?? "sem imagem"; return saida; }
            Estado = fc.Estado;
            if (fc.Seq == ultima && saida.L > 16) return saida;
            ultima = fc.Seq;
            int x0 = (int)(x * img.L), y0 = (int)(y * img.A);
            int w = Math.Max(2, Math.Min(img.L - x0, (int)Math.Round(l * img.L))), h = Math.Max(2, Math.Min(img.A - y0, (int)Math.Round(a * img.A)));
            saida.Garantir(w, h); saida.TemAlfa = img.TemAlfa;
            int linhaO = img.L * 4, linhaD = w * 4;
            for (int yy = 0; yy < h; yy++) Buffer.BlockCopy(img.Px, (y0 + yy) * linhaO + x0 * 4, saida.Px, yy * linhaD, linhaD);
            Seq++;
            return saida;
        }
    }
}
