// (0.1.33) MAT-0054: Banco de imagens do Cast. Imagens prontas para a capa e para a Via Sacra, separadas em coleções
// (Natal, Via Sacra, Páscoa…). Aqui ficam na pasta de dados (banco\<coleção>\); a nuvem da paróquia (NuvemBanco.cs) leva
// e traz entre os computadores. Escolher uma imagem para a capa copia o arquivo para a pasta da capa (como "Escolher arquivo…").
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MiguelAngelusCast.Motor
{
    public static class Banco
    {
        public static string Pasta => Path.Combine(Program.PastaDados, "banco");
        static string PastaMini => Path.Combine(Program.PastaDados, "banco-miniaturas");
        static string ArqApagados => Path.Combine(Program.PastaDados, "banco-apagados.json");
        static readonly string[] exts = { ".jpg", ".jpeg", ".png", ".webp", ".bmp" };
        public static bool EhImagem(string f) => exts.Contains(Path.GetExtension(f).ToLowerInvariant());
        public static string Limpo(string s) => string.Join("", (s ?? "").Trim().Where(ch => !Path.GetInvalidFileNameChars().Contains(ch))).Trim().TrimEnd('.');
        public static string PastaColecao(string nome) => Path.Combine(Pasta, Limpo(nome));

        public sealed record Img(string Colecao, string Nome, string Caminho);
        public static List<string> Colecoes()
        {
            if (!Directory.Exists(Pasta)) return new List<string>();
            return Directory.GetDirectories(Pasta).Select(Path.GetFileName).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
        public static List<Img> Imagens(string colecao)
        {
            var p = PastaColecao(colecao);
            if (!Directory.Exists(p)) return new List<Img>();
            return Directory.GetFiles(p).Where(EhImagem).OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase)
                .Select(f => new Img(colecao, Path.GetFileNameWithoutExtension(f), f)).ToList();
        }

        /// <summary>Miniatura (JPG ~240 px) em data URI, guardada para não redesenhar sempre.</summary>
        public static string Miniatura(string caminho)
        {
            try
            {
                var fi = new FileInfo(caminho);
                var chave = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(caminho.ToLowerInvariant() + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks)))[..20];
                Directory.CreateDirectory(PastaMini);
                var mini = Path.Combine(PastaMini, chave + ".jpg");
                if (!File.Exists(mini))
                {
                    using var src = new Bitmap(caminho);
                    float esc = Math.Min(1f, 240f / Math.Max(src.Width, src.Height));
                    int w = Math.Max(1, (int)(src.Width * esc)), h = Math.Max(1, (int)(src.Height * esc));
                    using var b = new Bitmap(w, h);
                    using (var g = Graphics.FromImage(b)) { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.DrawImage(src, 0, 0, w, h); }
                    var enc = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
                    using var ps = new EncoderParameters(1) { Param = { [0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 82L) } };
                    b.Save(mini, enc, ps);
                }
                return "data:image/jpeg;base64," + Convert.ToBase64String(File.ReadAllBytes(mini));
            }
            catch (Exception e) { Registro.Erro("banco: miniatura " + caminho, e); return ""; }
        }

        public static object Info(string msg = null) => new
        {
            tipo = "banco", msg, estado = Nuvem.BancoNuvem.Estado, rodando = Nuvem.BancoNuvem.Rodando, conectado = Nuvem.Conectado,
            colecoes = Colecoes().Select(c => new { nome = c, imagens = Imagens(c).Select(i => new { nome = i.Nome, caminho = i.Caminho, mini = Miniatura(i.Caminho) }) })
        };

        /// <summary>Copia imagens do computador para uma coleção (cria a coleção). Devolve quantas entraram.</summary>
        public static int Importar(string colecao, IEnumerable<string> arquivos)
        {
            var p = PastaColecao(colecao); Directory.CreateDirectory(p); int n = 0;
            foreach (var a in arquivos.Where(EhImagem))
            {
                var nome = Limpo(Path.GetFileNameWithoutExtension(a)); if (nome == "") nome = "imagem";
                var dest = Path.Combine(p, nome + Path.GetExtension(a).ToLowerInvariant());
                for (int i = 2; File.Exists(dest); i++) dest = Path.Combine(p, nome + " (" + i + ")" + Path.GetExtension(a).ToLowerInvariant());
                File.Copy(a, dest); n++;
                TirarApagado(colecao, Path.GetFileName(dest));
            }
            return n;
        }

        /// <summary>Manda a imagem para a Lixeira do Windows e anota, para a nuvem não trazer de volta (e apagar lá também).</summary>
        public static void Apagar(string caminho)
        {
            var col = Path.GetFileName(Path.GetDirectoryName(caminho)); var nome = Path.GetFileName(caminho);
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(caminho, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            var l = Apagados(); l.Add(col + "/" + nome); GravarApagados(l);
        }
        public static HashSet<string> Apagados()
        {
            try { if (File.Exists(ArqApagados)) return new HashSet<string>(JsonSerializer.Deserialize<List<string>>(File.ReadAllText(ArqApagados)), StringComparer.OrdinalIgnoreCase); } catch { }
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
        public static void GravarApagados(HashSet<string> l) { try { File.WriteAllText(ArqApagados, JsonSerializer.Serialize(l.ToList())); } catch { } }
        static void TirarApagado(string col, string nome) { var l = Apagados(); if (l.Remove(col + "/" + nome)) GravarApagados(l); }
    }
}
