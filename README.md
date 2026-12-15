# MiguelAngelus Cast

Programa de código aberto para **transmitir celebrações** (Missas, adorações, terços) ao vivo,
feito pela Pascom da Paróquia São José Operário (Ilha do Governador, RJ).

Não é um concorrente do OBS: é um programa simples, pensado no jeito de transmitir uma Missa —
com o **roteiro da celebração** (cada momento já sabe a cena, a câmera e a posição), a **capa da live**
gerada com a cor litúrgica, e o **controle pelo celular** do [MiguelAngelus](https://github.com/dobylucky78-droid/miguelangelus).
Funciona junto com o MiguelAngelus ou sozinho.

## Situação

| Versão | O que tem |
|---|---|
| **0.0.1** (em construção) | Mesa de corte: cenas (câmera NDI, imagem, cor, barras de teste), preview e programa, transições (corte, esmaecer, virar página) · **gravar e transmitir** para YouTube, Facebook e Instagram ao mesmo tempo (codifica uma vez; se um destino cai, só ele reconecta) |
| próximas da v0 | som (limitador, atraso, mesa abaixa nos vídeos) · roteiro e perfis de celebração · capa da live · criar as lives no YouTube · celular |
| 0.1 | câmera PTZ **seguindo o celebrante** (rosto cadastrado com autorização) — testes em `kit-rastreio/` |
| **0.1.9** | cenas com camadas, som por cena, tela/janela e página da internet · **telão inteiro do MiguelAngelus** por NDI · roteiro que **segue o MiguelAngelus** (prepara a próxima cena faltando N slides, câmera livre prepara) · seguir/achar uma **pessoa cadastrada** por momento · fundos temáticos · miniaturas ao vivo · Stream Dock com retorno nas teclas |
| **0.1.10** | **posição da câmera PTZ salva na cena** (o Cast lê as coordenadas da câmera e guarda na cena, nada é gravado na câmera) · cena no Preview já leva a câmera livre para a posição · chamar a posição pelo Stream Deck · achar/seguir uma pessoa a partir da posição da cena · o momento do roteiro vale mais que a cena |
| **0.1.11** | **instalador** (como o do MiguelAngelus) e **atualização automática** pelo GitHub, só com instalador assinado |
| **0.1.12** | **escolher quais celebrações da agenda transmitir** e, no Início, qual vai ao ar · **sincronização pelo Google Drive** (mesma conta e pasta do MiguelAngelus, subpasta Cast; chaves e rostos nunca vão) · aviso de **câmera sem IP**, com o IP tirado do nome NDI |
| **0.1.13** | **som sem estalos** ("toc toc" na transmissão: reserva de 60 ms entre a mesa e o codificador) · **roteiro e agenda do MiguelAngelus de outro computador** (pelo IP que vem no NDI, sem depender do nome do computador na rede) · ao vivo: a tela **não rola mais** quando o momento muda (Stream Dock); caixa "rolar a lista" |
| **0.1.14** | **cenas agrupadas** por câmera, telão, capa, vídeos… (grupos que abrem e fecham; caixa "agrupar por câmera") · botão **🔒 Travar a tela** no Ao vivo (Preview e Programa não saem da vista) · **movimento de câmera programado**: ponto final na cena, velocidade e "vai e volta", a câmera anda devagar quando a cena entra no ar · aviso de **telão do MiguelAngelus fechado** na cena |
| **0.1.15** | **🎙 homilia gravada à parte**, sozinha: quando o momento Homilia vai ao ar com a live ou a gravação ligadas, o Cast grava também um arquivo só dela (subpasta Momentos); qualquer momento pode ser marcado no Roteiro; reaproveita o vídeo da live (não pesa). **📱 Versão em pé** depois da Missa, seguindo o rosto do padre (também de qualquer vídeo, com trecho e atraso do som). **✂ Aba Cortes**: transcrição no próprio computador (Whisper, modelo baixado uma vez; nada sai do computador), sugestões de trechos com o motivo, corte com legenda, voz no volume das redes, música de fundo (pasta Músicas de fundo) e vinhetas de abertura/encerramento (pasta Vinhetas). Publicar continua com a equipe e com a autorização de quem pregou |
| **0.1.16** | **☁ homilias e cortes na nuvem, para cortar em casa:** depois da Missa (live e gravação desligadas), a homilia em pé (reduzida para ~2,5 Mbps) com a transcrição e os cortes prontos sobem para a pasta "MiguelAngelus/Cast Momentos" do Google Drive da paróquia (envio retomável); em outro computador ligado à conta, a aba Cortes mostra o que está na nuvem e baixa com um clique. Espaço do Cast e da conta, link "Abrir no Drive" (com a conta da paróquia) e política para todos: limite em GB, apagar homilias e cortes por idade (vai para a lixeira do Drive), "Liberar espaço". **Publicar um corte:** "▶ YouTube (privado)" envia como Short privado (a equipe publica no Studio); "Instagram / Facebook…" e "YouTube Studio…" copiam a legenda, abrem a página e mostram o vídeo na pasta. **Capa do corte** gerada sozinha (1080×1920): fundo do vídeo de encerramento desfocado, brasão, a frase principal do trecho, a data da homilia e o logo da Pascom; dá para mudar a frase e a data, vai como miniatura para o YouTube e fica ao lado do corte para usar no Instagram; ao publicar, o vídeo vai com a capa no 1º segundo (pasta "Cortes\Com capa"), para ela aparecer no feed. |
| **0.1.17** | **🎨 Capa da live com a cara de cada paróquia:** 9 disposições (arco, imagem inteira, central, faixa, dividida, vitral, cartão, só letras, padroeiro), fundos novos (degradê, vinheta, manchas, pergaminho, linho, pedra, madeira, liso, o tema do dia e a foto desfocada), 6 jeitos de letras (só fontes que já vêm no Windows), divisor e moldura à escolha, **cor da paróquia** (como cor principal ou só no destaque), nome da paróquia e do padroeiro, posição e tamanho do brasão e do logo. **🎲 Sugestões:** 6 combinações que combinam, desenhadas com os textos de verdade; um clique aplica. **Estilos da paróquia** guardados com nome. Cada Cast novo já começa com uma combinação sorteada. A capa do corte usa as mesmas letras e a cor da paróquia. **Som:** contador de faltas e descartes no rodapé do Ao vivo e no registro, com a hora. |

## Baixar

O programa pronto (assinado) fica em **Releases**: baixe o **`Instalar-MiguelAngelus-Cast.exe`** e instale (não pede administrador). A partir da 0.1.11 o Cast avisa quando sai versão nova e se atualiza sozinho, quando você mandar. Até a 0.1.10 ele vinha em `.zip`.

## Pastas

- `programa/` — o MiguelAngelus Cast (.NET 8, tela em HTML com WebView2)
  - `Motor/` — vídeo: fontes, mistura, transições
  - `web/` — a tela
- `kit-rastreio/` — kit de testes do rastreio da PTZ (gera telemetria para ajustar a 0.1)
- `marca/` — ícone
- `instalador/` — instalador (Inno Setup 6) e `gerar_versao_cast.ps1`, que publica, assina e monta a versão

## Compilar

Precisa do .NET 8 SDK e do **FFmpeg LGPL** (build `ffmpeg-master-latest-win64-lgpl-shared` do BtbN, no GitHub): copie `ffmpeg.exe`, as DLLs e o `LICENSE.txt` para `programa/ffmpeg/` (essa pasta não vai para o repositório). Use a versão **LGPL**, nunca a GPL: o Cast é MIT. Para rodar, o computador precisa do **NDI Runtime** (vem no NDI Tools) para as câmeras NDI
e do **WebView2** (já vem no Windows 10/11).

**Modelo de reconhecimento (SFace):** o arquivo `face_recognition_sface_2021dec.onnx` (37 MB) passa do limite de envio do GitHub e não está no repositório. Baixe do OpenCV Zoo (https://github.com/opencv/opencv_zoo/tree/main/models/face_recognition_sface) e coloque em `programa/modelos/` (e em `kit-rastreio/modelos/`). O detector YuNet já está aqui. No zip do Releases ele já vem.

```
cd programa
dotnet publish -c Release -o ..\saida
```

O programa sai "self-contained": não precisa instalar o .NET no computador da igreja.

## Dados e privacidade

- Ajustes e cenas ficam em `%LOCALAPPDATA%\MiguelAngelusCast`, só naquele computador — a não ser que você ligue a **sincronização pela nuvem** (0.1.12): aí cenas, câmeras, roteiros, capa, rastreio e joysticks vão para o **Google Drive da própria paróquia** (pasta `MiguelAngelus/Cast`, a mesma conta do MiguelAngelus, escopo que só enxerga o que os dois programas criaram). Nada passa por servidor nosso.
- Chaves e autorizações das plataformas ficam criptografadas no computador e **nunca** vão para o repositório, o backup ou a nuvem.
- O rosto cadastrado para o rastreio (0.1) é dado sensível (LGPD): só com autorização por escrito, fica só no computador (nem a nuvem leva) e pode ser apagado.

## Licença

MIT — veja `LICENSE`. Componentes de terceiros mantêm as suas licenças (FFmpeg: LGPL 2.1, roda como programa separado; WebView2: Microsoft; NDI: termos da Vizrt NDI AB;
modelos do kit de rastreio: YuNet MIT, SFace Apache 2.0; recorte de pessoa do 🌄 Fundo: PP-HumanSeg do PaddleSeg, via OpenCV Zoo, Apache 2.0 — licença em `programa/modelos/LICENSE_pphumanseg.txt`).
