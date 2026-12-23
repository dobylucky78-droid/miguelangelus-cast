// (23/12/2026) 🔴 Ao vivo no site da paróquia (Clara Press): depois de cada leitura das lives do canal (a cada 5 min e
// logo depois de entrar no ar / encerrar), grava "MiguelAngelus/Cast/ao-vivo.json" na nuvem só com as lives PÚBLICAS
// que estão no ar ou agendadas: id, título, hora, estado e link. Nada de chave, privadas/não listadas ou números.
// Só grava se a lista mudou. Não entra na sincronização dos ajustes (o nome não está em Ajustes).
using System;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using MiguelAngelusCast.Motor;

namespace MiguelAngelusCast
{
    static partial class Nuvem
    {
        static string aoVivoVisto;   // o que já foi para a nuvem nesta sessão
        static bool aoVivoGravando;

        public static string AoVivoJson()
        {
            var lista = YouTube.Lives
                .Where(l => l.Privacidade == "public" && l.Id != "" && l.Estado is "live" or "liveStarting" or "created" or "ready" or "testing")
                .OrderBy(l => l.Inicio).Take(10)
                .Select(l => new
                {
                    id = l.Id,
                    titulo = l.Titulo.Length > 140 ? l.Titulo[..140] : l.Titulo,
                    inicio = l.Inicio == default ? "" : l.Inicio.ToString("yyyy-MM-ddTHH:mm"),
                    estado = l.Estado is "live" or "liveStarting" ? "aovivo" : "agendada",
                    link = l.Link,
                })
                .ToList();
            return JsonSerializer.Serialize(new { lista });
        }

        public static async Task AoVivoParaSite()
        {
            if (!Conectado || aoVivoGravando || YouTube.Lido == default) return;
            var corpo = AoVivoJson();
            if (corpo == aoVivoVisto) return;
            aoVivoGravando = true;
            try
            {
                var dados = Encoding.UTF8.GetBytes(corpo.Insert(1, $"\"gerado\":\"{DateTime.Now:yyyy-MM-ddTHH:mm:ss}\","));
                var pid = await Pasta();
                string id = null;
                using (var d = await Json(() => new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get,
                    Api + "files?fields=files(id)&q=" + Uri.EscapeDataString($"name='ao-vivo.json' and trashed=false and '{pid}' in parents"))))
                {
                    var l = d.RootElement.GetProperty("files");
                    if (l.GetArrayLength() > 0) id = l[0].GetProperty("id").GetString();
                }
                await Subir("ao-vivo.json", id, dados);
                aoVivoVisto = corpo;
                Registro.Info("nuvem: ao-vivo.json para o site (" + YouTube.Lives.Count(l => l.Privacidade == "public") + " live(s) pública(s))");
            }
            catch (Exception e) { Registro.Info("nuvem: ao-vivo.json não foi: " + e.Message); }
            finally { aoVivoGravando = false; }
        }
    }
}
