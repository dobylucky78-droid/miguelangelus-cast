// (0.1.33) MAT-0054: o Banco de imagens na nuvem da paróquia. Mesma conta e mesma pasta "MiguelAngelus":
//   MiguelAngelus / Cast Imagens / <coleção> / imagens
// Junta os dois lados pelo nome: o que só está aqui sobe, o que só está lá desce. Apagar aqui (vai para a Lixeira do
// Windows) manda o da nuvem para a lixeira do Drive. Não mexe em nada fora de "Cast Imagens".
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using MiguelAngelusCast.Motor;

namespace MiguelAngelusCast
{
    static partial class Nuvem
    {
        public static class BancoNuvem
        {
            public static volatile string Estado = "";
            static Task tarefa;
            public static bool Rodando => tarefa != null && !tarefa.IsCompleted;

            static string Tipo(string nome) => Path.GetExtension(nome).ToLowerInvariant() switch
            {
                ".png" => "image/png", ".webp" => "image/webp", ".bmp" => "image/bmp", _ => "image/jpeg"
            };
            static async Task<Dictionary<string, string>> Filhos(string pid, bool pastas)
            {
                var r = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); string pagina = null;
                do
                {
                    var q = $"'{pid}' in parents and trashed=false and mimeType{(pastas ? "=" : "!=")}'{TipoPasta}'";
                    var url = Api + "files?pageSize=1000&fields=nextPageToken,files(id,name)&q=" + Uri.EscapeDataString(q) + (pagina != null ? "&pageToken=" + Uri.EscapeDataString(pagina) : "");
                    using var d = await Json(() => new HttpRequestMessage(HttpMethod.Get, url));
                    foreach (var f in d.RootElement.GetProperty("files").EnumerateArray()) r[f.GetProperty("name").GetString()] = f.GetProperty("id").GetString();
                    pagina = d.RootElement.TryGetProperty("nextPageToken", out var np) ? np.GetString() : null;
                } while (pagina != null);
                return r;
            }
            static async Task Subir(string pid, string caminho)
            {
                var dados = await File.ReadAllBytesAsync(caminho); var nome = Path.GetFileName(caminho);
                (await Enviar(() =>
                {
                    var multi = new MultipartContent("related");
                    multi.Add(new StringContent(JsonSerializer.Serialize(new { name = nome, parents = new[] { pid } }), Encoding.UTF8, "application/json"));
                    multi.Add(new ByteArrayContent(dados) { Headers = { ContentType = new MediaTypeHeaderValue(Tipo(nome)) } });
                    return new HttpRequestMessage(HttpMethod.Post, ApiUpload + "files?uploadType=multipart&fields=id") { Content = multi };
                })).Dispose();
            }

            /// <summary>Sincroniza em segundo plano; "fim" é chamado no fim (na linha da tarefa) com o resumo.</summary>
            public static void Sincronizar(Action<string> fim)
            {
                if (Rodando) return;
                if (!Conectado) { Estado = "a nuvem não está conectada (Ajustes › Nuvem)"; fim?.Invoke(Estado); return; }
                tarefa = Task.Run(async () =>
                {
                    int subiram = 0, desceram = 0, apagadas = 0; string msg;
                    try
                    {
                        Estado = "☁ conferindo o banco de imagens…";
                        var raiz = await AcharOuCriarPasta("MiguelAngelus", "root");
                        var bancoId = await AcharOuCriarPasta("Cast Imagens", raiz);
                        var remotas = await Filhos(bancoId, true);
                        var apagados = Banco.Apagados(); var apagadosFeitos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var col in Banco.Colecoes().Union(remotas.Keys, StringComparer.OrdinalIgnoreCase).ToList())
                        {
                            if (!remotas.TryGetValue(col, out var cid)) cid = await AcharOuCriarPasta(col, bancoId);
                            var la = await Filhos(cid, false);
                            var pasta = Banco.PastaColecao(col); Directory.CreateDirectory(pasta);
                            var aqui = Directory.GetFiles(pasta).Where(Banco.EhImagem).ToDictionary(Path.GetFileName, f => f, StringComparer.OrdinalIgnoreCase);
                            foreach (var (nome, f) in aqui)
                                if (!la.ContainsKey(nome)) { Estado = $"☁ enviando {col} › {nome}"; await Subir(cid, f); subiram++; }
                            foreach (var (nome, id) in la)
                            {
                                var chave = col + "/" + nome;
                                if (apagados.Contains(chave))
                                {
                                    (await Enviar(() => new HttpRequestMessage(HttpMethod.Patch, Api + "files/" + id + "?fields=id") { Content = new StringContent("{\"trashed\":true}", Encoding.UTF8, "application/json") })).Dispose();
                                    apagadosFeitos.Add(chave); apagadas++; continue;
                                }
                                if (aqui.ContainsKey(nome) || !Banco.EhImagem(nome)) continue;
                                Estado = $"☁ baixando {col} › {nome}";
                                var dados = await Baixar(id);
                                var dest = Path.Combine(pasta, Banco.Limpo(nome));
                                await File.WriteAllBytesAsync(dest + ".baixando", dados);
                                File.Move(dest + ".baixando", dest, true); desceram++;
                            }
                        }
                        // o que já foi para a lixeira lá não precisa mais ficar anotado
                        if (apagadosFeitos.Count > 0) { apagados.ExceptWith(apagadosFeitos); Banco.GravarApagados(apagados); }
                        msg = subiram + desceram + apagadas == 0 ? "☁ banco de imagens em dia" :
                            "☁ banco de imagens: " + string.Join(", ", new[] { subiram > 0 ? subiram + " enviada(s)" : null, desceram > 0 ? desceram + " recebida(s)" : null, apagadas > 0 ? apagadas + " apagada(s) na nuvem" : null }.Where(s => s != null));
                        Registro.Info(msg);
                    }
                    catch (Exception e) { msg = "☁ banco de imagens: não sincronizou (" + e.Message + ")"; Registro.Erro("nuvem: banco de imagens", e); }
                    Estado = msg + " · " + DateTime.Now.ToString("HH:mm");
                    fim?.Invoke(Estado);
                });
            }
        }
    }
}
