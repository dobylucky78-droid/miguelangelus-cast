'use strict';
// Tela do MiguelAngelus Cast. Conversa com o programa (C#) por mensagens JSON (chrome.webview);
// os monitores chegam por um buffer compartilhado (RGBA, preview em cima e programa embaixo).
const $ = s => document.querySelector(s), $$ = s => [...document.querySelectorAll(s)];
const NO_APP = !!window.chrome?.webview;
const enviar = m => NO_APP && window.chrome.webview.postMessage(m);
const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[c]);

const E = { cenas: [], preview: null, programa: null, efeito: 'esmaecer', duracao: 500, emTransicao: false };
let mon = null;                       // { buf, l, a }
const ctxPv = $('#cvPv').getContext('2d'), ctxPg = $('#cvPg').getContext('2d');

// ---------- tema (guardado neste computador) ----------
function aplicarTema(t) {
  $('#app').classList.toggle('claro', t === 'claro');
  $('#btnTema').textContent = t === 'claro' ? 'Tema escuro' : 'Tema claro';
  try { localStorage.setItem('cast.tema', t); } catch {}
}
let tema = 'escuro'; try { tema = localStorage.getItem('cast.tema') || 'escuro'; } catch {}
aplicarTema(tema);
$('#btnTema').onclick = () => { tema = tema === 'claro' ? 'escuro' : 'claro'; aplicarTema(tema); };

// ---------- (0.1.1) tela de abertura: fica 10 segundos (sincronizando ou não com o MiguelAngelus); um clique pula ----------
const SPLASH = { ini: Date.now(), fechada: false, timer: 0 };
function fecharSplash(espera = 0) {
  if (SPLASH.fechada) return;
  clearTimeout(SPLASH.timer);
  SPLASH.timer = setTimeout(() => {
    if (SPLASH.fechada) return;
    SPLASH.fechada = true;
    SPLASH.fechouEm = Math.round(performance.now());           // para conferir quanto tempo ficou
    SPLASH.ultimo = $('#splashStatus').textContent;
    $('#splash').classList.add('saindo');
    setTimeout(() => $('#splash').remove(), 400);
  }, Math.max(0, espera));
}
function splashMiguel(m) {
  if (SPLASH.fechada) return;
  const passou = Date.now() - SPLASH.ini;
  if (!m.erro) {                                        // achou: mostra de onde e completa os 10 s
    $('#splashStatus').textContent = 'Sincronizado com o MiguelAngelus' + (m.origem && m.origem !== '127.0.0.1' ? ' (' + m.origem + ')' : '');
    fecharSplash(10000 - passou);
  } else if (!/procurando/i.test(m.erro)) {            // procurou e não achou: segue sem ele, completando os 10 s
    $('#splashStatus').textContent = 'MiguelAngelus não encontrado — seguindo sem ele';
    fecharSplash(10000 - passou);
  }
}
setTimeout(() => fecharSplash(), 10000);      // 10 segundos e segue
$('#splash')?.addEventListener('click', () => fecharSplash());   // pressa: um clique fecha
enviar({ tipo: 'miguelPedir' });

// ---------- (0.1.1) Sobre: no logotipo ou no nome do programa ----------
function abrirSobre() { const d = $('#dlgSobre'); if (!d.open) d.showModal(); }
$('.marca').onclick = abrirSobre;
$('.marca').onkeydown = e => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); abrirSobre(); } };
$$('[data-sec="botoes"] [data-link]').forEach(b => b.onclick = () => enviar({ tipo: 'abrirLink', url: b.dataset.link }));   // (0.1.11)
$$('#dlgSobre [data-link]').forEach(b => b.onclick = () => enviar({ tipo: 'abrirLink', url: b.dataset.link }));
$('#dlgSobre').onclick = e => {      // clique fora (no fundo escuro) fecha
  const d = e.currentTarget, r = d.getBoundingClientRect();
  if (e.target === d && (e.clientX < r.left || e.clientX > r.right || e.clientY < r.top || e.clientY > r.bottom)) d.close();
};

// ---------- navegação ----------
$$('nav [data-tela]').forEach(b => b.onclick = () => {
  $$('nav [data-tela]').forEach(x => x.classList.toggle('sel', x === b));
  $$('main > section').forEach(s => s.hidden = s.dataset.tela !== b.dataset.tela);
  if (typeof aplicarTrava === 'function') aplicarTrava();   // (0.1.14) a trava da tela vale só no Ao vivo
  const rt = b.dataset.tela === 'rastreio';
  enviar({ tipo: 'rtVisivel', sim: rt });
  if (rt) { enviar({ tipo: 'rtAbrir' }); enviar({ tipo: 'camPedir' }); enviar({ tipo: 'rtPessoas' }); }
  if (b.dataset.tela === 'inicio' && typeof pedirInicio === 'function') pedirInicio();
  if (b.dataset.tela === 'roteiro') enviar({ tipo: 'rotPedir' });
});

// ---------- mensagens do programa ----------
if (NO_APP) {
  window.chrome.webview.addEventListener('sharedbufferreceived', e => {
    const d = e.additionalData || {};
    if (d.tipo === 'monitores') mon = { buf: e.getBuffer(), l: d.l, a: d.a, miniL: d.miniL, miniA: d.miniA, miniMax: d.miniMax || 0, vez: 0 };
  });
  window.chrome.webview.addEventListener('message', e => {
    const m = e.data;
    if (m.tipo === 'quadro') desenharMonitores();
    else if (m.tipo === 'estado') { Object.assign(E, m); if (m.perfil && $('#ajPerfil')) $('#ajPerfil').value = m.perfil; renderCenas(); renderEfeitos(); if (typeof camadasEstado === 'function') camadasEstado(); if (typeof trnEstado === 'function') trnEstado(); if (typeof podEstado === 'function') podEstado(); if (typeof renderRoVivo === 'function') { renderRoVivo(); if (!document.activeElement?.closest('#roLista')) renderRoLista(); } }
    else if (m.tipo === 'numeros') $('#numeros').textContent = `Saída ${E.saida || ''} · ${String(m.qps).replace('.', ',')} q/s · ${String(m.ms).replace('.', ',')} ms por quadro${m.atrasos ? ' · ' + m.atrasos + ' atrasos' : ''} · som: ${m.faltas || m.descartes ? `${m.faltas || 0} ${m.faltas === 1 ? 'falta' : 'faltas'} · ${m.descartes || 0} ${m.descartes === 1 ? 'descarte' : 'descartes'}` : 'sem falhas'}${m.cpu != null ? ' · processador ' + m.cpu + '%' : ''}${m.alivio ? ' · ⚠ alívio: prévia pausada' : ''}${m.ndi >= 0 ? ' · NDI: ' + (m.ndi ? m.ndi + ' recebendo' : 'ninguém recebendo') : ''}`;
    else if (m.tipo === 'versao') { $('#versao').textContent = 'versão ' + m.versao; $('#splashVersao').textContent = 'Versão ' + m.versao; $('#sobreVersao').textContent = 'versão ' + m.versao; }
    else if (m.tipo === 'fontesNdi') { preencherNdi(m.lista, m.erro); if (typeof cmNdi === 'function') cmNdi(m.lista, m.erro); }
    else if (m.tipo === 'camadaImagem') cmImagem(m);
    else if (m.tipo === 'imagemEscolhida') $('#ncImagem').value = m.caminho;
    else if (m.tipo === 'videoEscolhido') $('#ncVideo').value = m.caminho;
    else if (m.tipo === 'transmissao') renderSaida(m);
    else if (m.tipo === 'nivel') renderNivel(m);
    else if (m.tipo === 'rastreio') renderRastreio(m);
    else if (m.tipo === 'cameras') { renderCameras(m); renderRtCameras(); renderCenas(); if (!document.activeElement?.closest('#roLista')) renderRoLista(); }
    else if (m.tipo === 'camMsg') camMsg(m.texto);
    else if (m.tipo === 'uvc') renderUvc(m);
    else if (m.tipo === 'camSel') CAM.sel = m.id;
    else if (m.tipo === 'roteiro') renderRoteiro(m);
    else if (m.tipo === 'capa') renderCapa(m);
  else if (m.tipo === 'viasacra') renderViaSacra(m);   // (0.1.33) viasacra.js
  else if (m.tipo === 'banco') renderBanco(m);
    else if (m.tipo === 'capaSug') renderSugestoes(m);
    else if (m.tipo === 'inicio') renderInicio(m);
    else if (m.tipo === 'rede') renderRede(m);
    else if (m.tipo === 'miguel') { splashMiguel(m); renderMiguel(m); }
    else if (m.tipo === 'yt') renderYt(m);
    else if (m.tipo === 'ytImportado') ytImportado(m);
    else if (m.tipo === 'ytChave') renderYtChave(m);
    else if (m.tipo === 'rtPessoas') { renderPessoas(m); PESSOAS = m.lista || []; if (!document.activeElement?.closest('#roLista')) renderRoLista(); }
    else if (m.tipo === 'sobre') { $('#soVersao').textContent = 'versão ' + m.versao; $('#soDados').textContent = m.dados; }
    else if (m.tipo === 'backupMsg') $('#bkMsg').textContent = m.msg;
    else if (m.tipo === 'atualizacao') mostrarAtualizacao(m);
    else if (m.tipo === 'nuvem') mostrarNuvem(m);
    else if (m.tipo === 'nuvemMsg') {
      $('#nuvMsg').textContent = m.msg; $('#nuvMsg').style.color = m.erro ? 'var(--erro, #e66)' : '';
      if (m.reiniciar) { $('#nuvReiniciar').hidden = false; if (confirm(m.msg + '\n\nReiniciar o Cast agora?')) enviar({ tipo: 'nuvemReiniciar' }); }
    }
    else if (m.tipo === 'atualizacaoMsg') { $('#atuMsg').textContent = m.msg; $('#atuMsg').style.color = m.erro ? 'var(--erro, #e66)' : ''; if (m.erro) $('#atuInstalar').disabled = false; }
    else if (m.tipo === 'inicioCk') renderInicioCk(m);
    else if (m.tipo === 'capaImg') { if (m.modo === 'mini') $('#inCapa').src = 'data:image/jpeg;base64,' + m.img; else if (m.modo === CP.modo) { $('#cpImg').src = 'data:image/jpeg;base64,' + m.img; CP.caixas = m.caixas || {}; renderCaixas(); } }
    else if (m.tipo === 'rotVideoEscolhido') videoEscolhido(m);
    else if (m.tipo === 'somCfg') renderSomCfg(m);
    else if (m.tipo === 'saidaCfg') { renderAjSaida(m); $('#ajMarcaTeste').checked = !!m.marcaTeste; $('#ajNdiSaida').checked = !!m.ndiSaida; $('#ajNdiNome').textContent = m.ndiSaidaNome || ''; $('#ajNdiEstado').textContent = m.ndiSaida ? (m.ndiSaidaEstado || '') : ''; }
    else if (m.tipo === 'equipamentos') mostrarEquip(m);   // (0.1.37)
    else if (m.tipo === 'codificadores') {
      codTestados = m.lista;
      // (0.1.23) e por que os da placa não funcionaram (ex.: driver da NVIDIA velho)
      const falhas = Object.entries(m.motivos || {}).filter(([c]) => /qsv|nvenc|amf/.test(c) && !/não há placa/.test(m.motivos[c])).map(([c, t]) => nomeCod(c) + ': ' + t);
      $('#ajCodInfo').textContent = (m.lista.length ? 'Funcionam aqui: ' + m.lista.map(nomeCod).join(', ') : 'Nenhum codificador funcionou.') + (falhas.length ? ' · Não funcionou: ' + falhas.join(' · ') : '');
      renderCod(); renderCompat(m.compat);
    }
    else if (m.tipo === 'compatEstado') renderCompat(m.compat);
    else if (m.tipo === 'aviso') { $('#avisoSaida').textContent = m.texto; setTimeout(() => $('#avisoSaida').textContent = '', 12000); }
  });
  enviar({ tipo: 'pronto' }); enviar({ tipo: 'rotPedir' }); enviar({ tipo: 'camPedir' }); enviar({ tipo: 'rtPessoas' });
}

// (0.1.36) 📺 tela "No ar" docada: o tamanho de cada aba fica guardado (puxador no canto)
const docasPg = $$('canvas.doca-pg');
$$('.doca').forEach(d => {
  const k = 'doca-' + d.dataset.doca;
  try { const l = +localStorage.getItem(k); if (l > 0) d.style.width = l + 'px'; } catch (_) {}
  let t; new ResizeObserver(() => { clearTimeout(t); t = setTimeout(() => { if (d.offsetParent) try { localStorage.setItem(k, Math.round(d.getBoundingClientRect().width)); } catch (_) {} }, 300); }).observe(d);
});
function desenharMonitores() {
  if (!mon) return;
  const n = mon.l * mon.a * 4;
  ctxPv.putImageData(new ImageData(new Uint8ClampedArray(mon.buf, 0, n), mon.l, mon.a), 0, 0);
  const imgPg = new ImageData(new Uint8ClampedArray(mon.buf, n, n), mon.l, mon.a);
  ctxPg.putImageData(imgPg, 0, 0);
  // (0.1.36) 📺 a tela "No ar" docada nas abas 🎓 Treinamento e 🎙 Podcast (só a que está à vista)
  for (const cv of docasPg) if (cv.offsetParent) (cv._ctx ||= cv.getContext('2d')).putImageData(imgPg, 0, 0);
  if (E.miniaturas && ++mon.vez % 3 === 0) desenharMinis();      // miniaturas: 5 vezes por segundo bastam
}
// (0.1.9) miniatura ao vivo em cada cena (backlog 2.1): o programa escreve, depois dos monitores, uma por cena
function desenharMinis() {
  if (!mon?.miniMax || !E.miniaturas) return;
  const base = mon.l * mon.a * 4 * 2, t = mon.miniL * mon.miniA * 4;
  $$('#cenas canvas.mini').forEach(cv => {
    const i = +cv.dataset.k; if (i >= mon.miniMax) return;
    (cv._ctx ||= cv.getContext('2d')).putImageData(new ImageData(new Uint8ClampedArray(mon.buf, base + i * t, t), mon.miniL, mon.miniA), 0, 0);
  });
}

// ---------- cenas ----------
// (0.1.9) "web:1920x1080@100|https://www.site.org/placar" -> "site.org" (arquivo do computador -> nome do arquivo)
function nomePagina(f) {
  const u = f.slice(f.indexOf('|') + 1);
  try { const x = new URL(u); return (x.protocol === 'file:' ? decodeURIComponent(x.pathname.split('/').pop()) : x.hostname.replace(/^www\./, '')).slice(0, 32); }
  catch { return u.slice(0, 32); }
}
const nomeTipo = f => !f ? '' : f.startsWith('ndi:') ? (/\(MiguelAngelus Tel[aã]o\)$/i.test(f) ? '📺 telão · ' + f.slice(4).replace(/\s*\(.*$/, '') : '📷 ' + f.slice(4)) : f.startsWith('imagem:') ? '🖼 ' + f.slice(7).split(/[\\/]/).pop() : f.startsWith('video:') ? '🎬 ' + f.slice(6).split(/[\\/]/).pop() : f.startsWith('cor:') ? '■ cor ' + f.slice(4) : f.startsWith('capa:') ? '✠ capa da live' + (f === 'capa:espera' ? ' · contagem' : '') : f.startsWith('tela:') ? '🖥 monitor ' + f.slice(5) : f.startsWith('janela:') ? '🗔 ' + f.slice(7).split('|')[0] : f.startsWith('fundo:') ? '🎨 fundo' : f.startsWith('web:') ? '🌐 ' + nomePagina(f) : f.startsWith('webcam:') ? '🎥 ' + f.slice(7) : '▦ barras de teste';
const corEstado = e => e === 'ok' || /^(pronto|tocando|terminou|preparando)/.test(e || '') ? 'var(--ok)' : e ? 'var(--av)' : 'var(--su)';

// (0.1.3) arrastar a cena com o mouse para mudar a ordem (o estado que chega no meio do arrasto espera o fim)
const ARR = { id: null, ativo: false, pos: -1, pendente: false, suprimir: false, fantasma: null, marca: null };

// (0.1.14) cenas agrupadas pelo "ativo": cada câmera, o telão, a capa, os vídeos… (muitas cenas da mesma câmera, cada
// uma numa posição, ficavam difíceis de achar). O grupo se fecha com um clique no título; a ordem e as teclas 1 a 9
// continuam as da lista inteira. Fica só neste computador (localStorage).
function grupoDaCena(c) {
  if ((c.id || '').startsWith('trn-')) return '🎓 Treinamento';
  if ((c.id || '').startsWith('pod-')) return '🎙 Podcast';         // (0.1.36) cenas da aba 🎙 Podcast     // (0.1.33) cenas da aba 🎓 Treinamento
  const f = c.fonte || '';
  if (f.startsWith('ndi:')) {
    const n = f.slice(4);
    if (/\(MiguelAngelus Tel[aã]o\)$/i.test(n)) return '📺 Telão do MiguelAngelus';
    if (/\(MiguelAngelus Letras\)$/i.test(n)) return '𝐀 Letras do MiguelAngelus';
    const ip = /(\d+\.\d+\.\d+\.\d+)\)?\s*$/.exec(n)?.[1];
    let cams = []; try { cams = CAM.lista; } catch (_) {}     // (CAM é declarado mais abaixo)
    const cam = cams.find(k => (k.Fonte && k.Fonte === n) || (ip && k.Ip === ip));
    return '📷 ' + (cam?.Nome || n.replace(/\s*\(.*$/, ''));
  }
  if (f.startsWith('webcam:')) { let cams = []; try { cams = CAM.lista; } catch (_) {} return '📷 ' + (cams.find(k => k.Fonte === f)?.Nome || f.slice(7)); }   // (0.1.31) câmera USB
  if (f.startsWith('capa:')) return '✠ Capa da live';
  if (f.startsWith('video:')) return '🎬 Vídeos';
  if (f.startsWith('imagem:')) return '🖼 Imagens';
  if (f.startsWith('tela:') || f.startsWith('janela:')) return '🖥 Telas e janelas';
  if (f.startsWith('web:')) return '🌐 Páginas';
  return '🎨 Cores e testes';
}
const lsCast = (k, v) => { try { if (v === undefined) return localStorage.getItem(k); localStorage.setItem(k, v); } catch (_) {} return null; };
const agruparCenas = () => lsCast('cenasAgrupar') !== '0';
function gruposFechados() { try { return new Set(JSON.parse(lsCast('cenasFechadas') || '[]')); } catch (_) { return new Set(); } }

// (0.1.33) atalhos: cada camada de "em todas as cenas" vira um botão de ligar/desligar ao lado de "🖼 Em todas as cenas"
function renderSobChips() {
  const box = $('#sobChips'); if (!box) return;
  const l = E.sobrepor || [];
  box.innerHTML = l.map((k, i) => `<button class="peq sob-chip ${k.ligada ? 'on' : ''}" data-i="${i}" title="${k.ligada ? 'No ar em todas as cenas: clique para tirar' : 'Desligada: clique para pôr em todas as cenas'}">${k.ligada ? '●' : '○'} ${esc(typeof cmNomeCamada === 'function' ? cmNomeCamada(k) : (k.nome || k.fonte))}</button>`).join('');
}
document.addEventListener('click', e => {
  const b = e.target.closest('.sob-chip'); if (!b) return;
  const l = JSON.parse(JSON.stringify(E.sobrepor || [])), k = l[+b.dataset.i]; if (!k) return;
  k.ligada = !k.ligada; E.sobrepor = l; renderSobChips();
  enviar({ tipo: 'sobrepor', camadas: l, gravar: true });
});
function renderCenas() {
  if (ARR.ativo) { ARR.pendente = true; return; }
  renderSobChips();
  const cena = id => E.cenas.find(c => c.id === id);
  const fech = c => telaoFechado(c) ? ' · ⚠ telão do MiguelAngelus fechado' : '';
  $('#nomePv').textContent = (cena(E.preview)?.nome || '') + fech(cena(E.preview));
  $('#nomePg').textContent = ((E.emTransicao ? '→ ' + (cena(E.para)?.nome || '') : cena(E.programa)?.nome) || '') + fech(cena(E.programa));
  const nova = `<button class="cena nova-btn" id="btnNova">＋ Cena</button>`;
  $('#cenasAgrupar').checked = agruparCenas();
  $('#cenas').classList.toggle('agrupadas', agruparCenas());
  if (!agruparCenas()) { $('#cenas').innerHTML = E.cenas.map((c, i) => htmlCena(c, i)).join('') + nova; }
  else {
    const grupos = new Map(), fechados = gruposFechados();
    E.cenas.forEach((c, i) => { const g = grupoDaCena(c); if (!grupos.has(g)) grupos.set(g, []); grupos.get(g).push(i); });
    $('#cenas').innerHTML = [...grupos].map(([g, is]) => {
      const fechado = fechados.has(g), temPg = is.some(i => E.cenas[i].id === E.programa), temPv = is.some(i => E.cenas[i].id === E.preview);
      return `<div class="grupo-cenas ${fechado ? 'fechado' : ''}">
        <button class="grupo-tit" data-grupo="${esc(g)}" title="${fechado ? 'Abrir' : 'Fechar'} o grupo">${fechado ? '▸' : '▾'} ${esc(g)} <span class="dica">${is.length}</span>
          ${temPg ? '<span class="gm gm-pg">no ar</span>' : ''}${temPv ? '<span class="gm gm-pv">preview</span>' : ''}</button>
        ${fechado ? '' : `<div class="cenas-g">${is.map(i => htmlCena(E.cenas[i], i)).join('')}</div>`}</div>`;
    }).join('') + `<div class="cenas-g">${nova}</div>`;
  }
  desenharMinis();
  renderMiniAjuste();
}
// (0.1.14) o telão do MiguelAngelus (fonte ou camada) chega preto porque a janela de projeção está fechada/minimizada
const telaoFechado = c => !!c && [c.estado, ...(c.estCamadas || [])].some(e => /^o tel[aã]o do MiguelAngelus est[aá] fechado/.test(e || ''));
function htmlCena(c, i) {
  const aviso = telaoFechado(c) ? `<span class="tipo aviso-telao" title="O MiguelAngelus manda tela preta enquanto a janela de projeção está fechada ou minimizada">⚠ abra o telão no MiguelAngelus</span>` : '';
  return `
    <button class="cena ${c.id === E.preview ? 'pv' : ''} ${c.id === E.programa ? 'pg' : ''} ${E.miniaturas ? 'com-mini' : ''}" data-id="${esc(c.id)}" data-i="${i}" title="${esc(c.estado && c.estado !== 'ok' ? c.estado : '')}">
      ${E.miniaturas && i < (mon?.miniMax ?? 40) ? `<canvas class="mini" width="${mon?.miniL || 192}" height="${mon?.miniA || 108}" data-k="${i}"></canvas>` : ''}
      ${i < 9 ? `<span class="n">${i + 1}</span>` : ''}
      <b>${esc(c.nome)}</b>
      <span class="tipo"><span class="dot" style="background:${corEstado(c.estado)}"></span>${esc(nomeTipo(c.fonte))}${c.camadas?.length ? ' · ⧉ ' + c.camadas.length : ''}${c.fonte?.startsWith('video:') && c.estado ? ' · ' + esc(c.estado.replace(/^pronto · /, '')) : ''}</span>
      ${aviso}
      <span class="acoes"><span data-acao="editar" title="Camadas: outra câmera, logo, selo…">✎</span><span data-acao="esq" title="Para a esquerda">◀</span><span data-acao="dir" title="Para a direita">▶</span><span data-acao="apagar" title="Apagar a cena">✕</span></span>
    </button>`;
}
$('#cenasAgrupar').onchange = e => { lsCast('cenasAgrupar', e.target.checked ? '1' : '0'); renderCenas(); };
function renderMiniAjuste() { const b = $('#apMini'); if (b) { b.textContent = E.miniaturas ? 'Ligado' : 'Desligado'; b.classList.toggle('ligado', !!E.miniaturas); } }
$('#apMini').onclick = () => enviar({ tipo: 'miniaturas', on: !E.miniaturas });

$('#cenas').addEventListener('click', e => {
  if (e.target.closest('#btnNova')) return abrirNova();
  const gt = e.target.closest('[data-grupo]');
  if (gt) { const f = gruposFechados(), g = gt.dataset.grupo; f.has(g) ? f.delete(g) : f.add(g); lsCast('cenasFechadas', JSON.stringify([...f])); return renderCenas(); }
  const b = e.target.closest('.cena[data-id]'); if (!b) return;
  const acao = e.target.closest('[data-acao]')?.dataset.acao, id = b.dataset.id;
  if (acao === 'apagar') {
    if (id === E.programa) return alert('A cena que está no programa não pode ser apagada.');
    if (confirm(`Apagar a cena "${E.cenas.find(c => c.id === id)?.nome}"?`)) enviar({ tipo: 'apagarCena', id });
  } else if (acao === 'editar') abrirCamadas(id);
  else if (acao === 'esq' || acao === 'dir') enviar({ tipo: 'mover', id, delta: acao === 'esq' ? -1 : 1 });
  else enviar({ tipo: 'preview', id });
});
// (0.1.7) botão direito na cena: Duplicar, Camadas, Renomear, Apagar
function fecharMenuCena() { $('#menuCena')?.remove(); }
function apagarCenaPergunta(id) {
  if (id === E.programa) return alert('A cena que está no programa não pode ser apagada.');
  if (confirm(`Apagar a cena "${E.cenas.find(c => c.id === id)?.nome}"?`)) enviar({ tipo: 'apagarCena', id });
}
$('#cenas').addEventListener('contextmenu', e => {
  const b = e.target.closest('.cena[data-id]'); if (!b) return;
  e.preventDefault(); fecharMenuCena();
  const id = b.dataset.id, c = E.cenas.find(k => k.id === id); if (!c) return;
  const m = document.createElement('div'); m.id = 'menuCena'; m.className = 'menu-cena';
  m.innerHTML = `<div class="mc-tit">${esc(c.nome)}</div>
    <button data-m="duplicar">⧉ Duplicar cena</button>
    <button data-m="camadas">✎ Camadas</button>
    <button data-m="renomear">Aa Renomear</button>
    <div class="mc-ren" hidden><input maxlength="60" value="${esc(c.nome)}"><button data-m="ok">OK</button></div>
    <hr>
    <div class="mc-tit" style="font-weight:normal">Aparece em:</div>
    ${[['', '🏠⛪ Casa e Igreja'], ['Casa', '🏠 Só em Casa'], ['Igreja', '⛪ Só na Igreja']].map(([p, r]) => `<button data-m="perfil" data-p="${p}">${(c.perfilCena || '') === p ? '✓ ' : ''}${r}</button>`).join('')}
    <hr>
    <button data-m="apagar" class="mc-perigo" ${id === E.programa ? 'disabled title="A cena no ar não pode ser apagada"' : ''}>✕ Apagar</button>`;
  document.body.appendChild(m);
  const r = m.getBoundingClientRect();
  m.style.left = Math.min(e.clientX, innerWidth - r.width - 8) + 'px';
  m.style.top = Math.min(e.clientY, innerHeight - r.height - 8) + 'px';
  const inp = m.querySelector('input');
  const renomear = () => { const v = inp.value.trim(); if (v && v !== c.nome) enviar({ tipo: 'renomearCena', id, nome: v }); fecharMenuCena(); };
  inp.addEventListener('keydown', ev => { ev.stopPropagation(); if (ev.key === 'Enter') renomear(); if (ev.key === 'Escape') fecharMenuCena(); });
  m.addEventListener('pointerdown', ev => ev.stopPropagation());
  m.addEventListener('click', ev => {
    const a = ev.target.closest('[data-m]')?.dataset.m; if (!a) return;
    if (a === 'duplicar') { enviar({ tipo: 'duplicarCena', id }); fecharMenuCena(); }
    else if (a === 'perfil') { enviar({ tipo: 'perfilCena', id, perfil: ev.target.closest('[data-m]').dataset.p }); fecharMenuCena(); }   // (0.1.37)
    else if (a === 'camadas') { fecharMenuCena(); abrirCamadas(id); }
    else if (a === 'renomear') { m.querySelector('.mc-ren').hidden = false; inp.focus(); inp.select(); }
    else if (a === 'ok') renomear();
    else if (a === 'apagar') { fecharMenuCena(); apagarCenaPergunta(id); }
  });
});
window.addEventListener('pointerdown', fecharMenuCena);
window.addEventListener('keydown', e => { if (e.key === 'Escape') fecharMenuCena(); });
window.addEventListener('blur', fecharMenuCena);

$('#cenas').addEventListener('pointerdown', e => {
  const b = e.target.closest('.cena[data-id]');
  if (!b || e.button !== 0 || e.target.closest('[data-acao]')) return;
  Object.assign(ARR, { id: b.dataset.id, x0: e.clientX, y0: e.clientY, ativo: false, pos: -1, botao: b });
});
window.addEventListener('pointermove', e => {
  if (!ARR.id) return;
  if (!ARR.ativo) {
    if (Math.hypot(e.clientX - ARR.x0, e.clientY - ARR.y0) < 8) return;       // um clique comum não vira arrasto
    ARR.ativo = true;
    const r = ARR.botao.getBoundingClientRect();
    ARR.dx = ARR.x0 - r.left; ARR.dy = ARR.y0 - r.top;
    ARR.fantasma = ARR.botao.cloneNode(true); ARR.fantasma.className += ' cena-fantasma'; ARR.fantasma.style.width = r.width + 'px';
    ARR.marca = document.createElement('i'); ARR.marca.className = 'cena-marca';
    document.body.append(ARR.fantasma, ARR.marca);
    ARR.botao.classList.add('arrastando'); document.body.classList.add('arrastando-cena');
  }
  e.preventDefault();
  Object.assign(ARR.fantasma.style, { left: e.clientX - ARR.dx + 'px', top: e.clientY - ARR.dy + 'px' });
  // a cena mais perto do ponteiro; antes ou depois dela, conforme o lado
  const bs = $$('#cenas .cena[data-id]');
  let melhor = null, dist = Infinity;
  bs.forEach(b => {
    const i = +b.dataset.i;    // (0.1.14) posição na lista inteira (com grupos, a ordem na tela não é a da lista)
    const r = b.getBoundingClientRect(), cx = r.left + r.width / 2, cy = r.top + r.height / 2;
    const d = Math.hypot((e.clientX - cx) / r.width, (e.clientY - cy) / r.height * 1.6);
    if (d < dist) { dist = d; melhor = { i, r, depois: e.clientX > cx }; }
  });
  if (!melhor) return;
  ARR.pos = melhor.i + (melhor.depois ? 1 : 0);
  const x = melhor.depois ? melhor.r.right + 4 : melhor.r.left - 4;
  Object.assign(ARR.marca.style, { left: x - 2 + 'px', top: melhor.r.top + 'px', height: melhor.r.height + 'px' });
});
function fimArrasto(e) {
  if (!ARR.id) return;
  const { id, ativo, pos } = ARR;
  ARR.id = null;
  if (!ativo) return;
  ARR.ativo = false; ARR.suprimir = true; setTimeout(() => ARR.suprimir = false, 60);   // o clique que vem junto com o soltar não põe no preview
  ARR.fantasma?.remove(); ARR.marca?.remove(); document.body.classList.remove('arrastando-cena');
  const de = E.cenas.findIndex(c => c.id === id);
  let para = pos > de ? pos - 1 : pos;
  if (e?.type === 'pointerup' && de >= 0 && pos >= 0 && para !== de) enviar({ tipo: 'moverPara', id, pos: para });
  ARR.pendente = false; renderCenas();
}
window.addEventListener('pointerup', fimArrasto);
window.addEventListener('pointercancel', fimArrasto);
window.addEventListener('keydown', e => { if (e.key === 'Escape' && ARR.ativo) { ARR.pos = -1; fimArrasto(); } }, true);
$('#cenas').addEventListener('click', e => { if (ARR.suprimir) { e.stopImmediatePropagation(); e.preventDefault(); ARR.suprimir = false; } }, true);
$('#cenas').addEventListener('dblclick', e => {
  const b = e.target.closest('.cena[data-id]');
  if (b && !e.target.closest('[data-acao]')) enviar({ tipo: 'direto', id: b.dataset.id });
});

// ---------- transição ----------
function renderEfeitos() {
  $$('#efeitos [data-ef]').forEach(b => b.classList.toggle('sel', b.dataset.ef === E.efeito));
  $('#dur').value = E.duracao; $('#durTxt').textContent = (E.duracao / 1000).toFixed(1).replace('.', ',') + ' s';
  $('#dur').disabled = E.efeito === 'corte';
  $('#btnTransicao').disabled = E.emTransicao;
}
$('#btnTransicao').onclick = () => enviar({ tipo: 'transicao' });
$$('#efeitos [data-ef]').forEach(b => b.onclick = () => enviar({ tipo: 'efeito', efeito: b.dataset.ef, ms: +$('#dur').value }));
$('#dur').oninput = () => { $('#durTxt').textContent = ($('#dur').value / 1000).toFixed(1).replace('.', ',') + ' s'; };
$('#dur').onchange = () => enviar({ tipo: 'efeito', efeito: E.efeito, ms: +$('#dur').value });

document.addEventListener('keydown', e => {
  if (e.target.closest('input,select,textarea') || $('[data-tela="mesa"]').hidden) return;
  if (e.key === ' ' || e.key === 'Enter') { e.preventDefault(); enviar({ tipo: 'transicao' }); }
  else if (/^[1-9]$/.test(e.key) && E.cenas[+e.key - 1]) enviar({ tipo: e.shiftKey ? 'direto' : 'preview', id: E.cenas[+e.key - 1].id });
});

// ---------- nova cena ----------
function abrirNova() {
  $('#novaCena').hidden = false; $('#ncNome').focus(); $('#ncErro').textContent = '';
  if ($('#ncTipo').value === 'ndi') enviar({ tipo: 'fontesNdi' });
}
$('#btnFecharNova').onclick = () => $('#novaCena').hidden = true;
$('#ncTipo').onchange = () => {
  $$('[data-nc]').forEach(el => el.hidden = el.dataset.nc !== $('#ncTipo').value);
  if ($('#ncTipo').value === 'ndi') enviar({ tipo: 'fontesNdi' });
  if ($('#ncTipo').value === 'captura' || $('#ncTipo').value === 'usb') pedirCapturas();
};
// (0.1.31) câmera USB: a lista vem junto com as capturas; a câmera cadastrada em Ajustes › Câmeras aparece pelo nome dela
$('#btnUsb').onclick = e => { e.preventDefault(); pedirCapturas(); };
function preencherUsb(webcams) {
  const cad = spec => { try { return CAM.lista.find(c => c.Fonte === spec); } catch { return null; } };
  $('#ncUsb').innerHTML = webcams.length ? webcams.map(x => { const c = cad(x.spec); return `<option value="${esc(x.spec)}">🎥 ${esc(c ? c.Nome + ' — ' + x.nome : x.nome)}</option>`; }).join('')
    : '<option value="">Nenhuma câmera USB encontrada (↻ para procurar de novo)</option>';
}
// (0.1.8) tela ou janela do computador
function pedirCapturas() { $('#ncCaptura').innerHTML = $('#ncUsb').innerHTML = '<option value="">procurando…</option>'; enviar({ tipo: 'capturas' }); }
$('#btnCaptura').onclick = e => { e.preventDefault(); pedirCapturas(); };
window.chrome?.webview?.addEventListener('message', ev => {
  const m = ev.data; if (m?.tipo !== 'capturas') return;
  const op = l => l.map(x => `<option value="${esc(x.spec)}">${esc(x.nome)}</option>`).join('');
  $('#ncCaptura').innerHTML = `<optgroup label="Monitor inteiro">${op(m.monitores || [])}</optgroup>` +
    (m.janelas?.length ? `<optgroup label="Uma janela (mesmo coberta por outras; não pode estar minimizada)">${op(m.janelas)}</optgroup>` : '');
  preencherUsb(m.webcams || []);
});
$('#btnNdi').onclick = e => { e.preventDefault(); $('#ncNdi').innerHTML = '<option>procurando…</option>'; enviar({ tipo: 'fontesNdi' }); };
$('#btnImagem').onclick = e => { e.preventDefault(); enviar({ tipo: 'escolherImagem' }); };
$('#btnVideo').onclick = e => { e.preventDefault(); enviar({ tipo: 'escolherVideo' }); };
// (0.1.9) o telão inteiro do MiguelAngelus (1.8.5: "MiguelAngelus Telão") vem primeiro, com nome claro
const ehTelao = n => /\(MiguelAngelus Tel[aã]o\)$/i.test(n || '');
const nomeNdi = n => ehTelao(n) ? '📺 Telão do MiguelAngelus — ' + n.replace(/\s*\(.*$/, '') : n;
function preencherNdi(lista, erro) {
  lista = [...lista].sort((a, b) => ehTelao(b) - ehTelao(a));
  $('#ncNdi').innerHTML = lista.length ? lista.map(n => `<option value="${esc(n)}">${esc(nomeNdi(n))}</option>`).join('')
    : `<option value="">${esc(erro || 'Nenhuma fonte NDI na rede ainda (↻ para procurar de novo)')}</option>`;
}
$('#btnCriar').onclick = () => {
  const tipo = $('#ncTipo').value; let fonte = 'barras';
  if (tipo === 'ndi') { if (!$('#ncNdi').value) return $('#ncErro').textContent = 'Escolha a fonte NDI.'; fonte = 'ndi:' + $('#ncNdi').value; }
  else if (tipo === 'imagem') { if (!$('#ncImagem').value) return $('#ncErro').textContent = 'Escolha a imagem.'; fonte = 'imagem:' + $('#ncImagem').value; }
  else if (tipo === 'video') { if (!$('#ncVideo').value) return $('#ncErro').textContent = 'Escolha o vídeo.'; fonte = 'video:' + $('#ncVideo').value; }
  else if (tipo === 'cor') fonte = 'cor:' + $('#ncCor').value;
  else if (tipo === 'usb') { if (!$('#ncUsb').value) return $('#ncErro').textContent = 'Escolha a câmera USB.'; fonte = $('#ncUsb').value; }
  else if (tipo === 'captura') { if (!$('#ncCaptura').value) return $('#ncErro').textContent = 'Escolha o monitor ou a janela.'; fonte = $('#ncCaptura').value; }
  else if (tipo === 'web') {
    let u = $('#ncWeb').value.trim(); if (!u) return $('#ncErro').textContent = 'Digite o endereço da página.';
    if (!/^[a-z]+:/i.test(u)) u = 'https://' + u;
    fonte = 'web:' + $('#ncWebTam').value + '@' + $('#ncWebZoom').value + '|' + u;
    if (!$('#ncNome').value.trim()) $('#ncNome').value = nomePagina('|' + u) || 'Página';
  }
  const capNome = () => { const t = $('#ncCaptura').selectedOptions[0]?.textContent || 'Tela'; return t.replace(/\s+\(.*\)$/, '').replace(/ · .*$/, '').slice(0, 40); };
  const nome = $('#ncNome').value.trim() || (tipo === 'usb' ? (CAM.lista.find(c => c.Fonte === fonte)?.Nome || fonte.slice(7)) : tipo === 'captura' ? capNome() : tipo === 'ndi' ? (ehTelao($('#ncNdi').value) ? 'Telão do MiguelAngelus' : $('#ncNdi').value) : tipo === 'cor' ? 'Cor' : tipo === 'imagem' ? $('#ncImagem').value.split(/[\\/]/).pop() : tipo === 'video' ? $('#ncVideo').value.split(/[\\/]/).pop().replace(/\.[^.]+$/, '') : 'Barras');
  enviar({ tipo: 'novaCena', nome, fonte, preencher: $('#ncAjuste').value === 'preencher' });
  $('#novaCena').hidden = true; $('#ncNome').value = '';
};

// ---------- gravar e transmitir ----------
const S = { aoVivo: false, gravando: false };
let SC = null, codTestados = null;
// (0.1.21) o do Windows (h264_mf) estragava o som da live: fica por último e com aviso
const nomeCod = c => ({ h264_qsv: 'Intel (placa)', h264_nvenc: 'NVIDIA (placa)', h264_amf: 'AMD (placa)', h264_mf: 'Windows (⚠ pode estragar o som da live)', libopenh264: 'OpenH264 (processador)' })[c] || c;
const corDest = e => /no ar|gravando/.test(e) ? 'var(--ok)' : /caiu|atrasado|parou/.test(e) ? 'var(--vivo)' : /conectando/.test(e) ? 'var(--av)' : 'var(--su)';

function renderSaida(m) {
  Object.assign(S, m);
  $('#btnGravar').classList.toggle('on', m.gravando);
  $('#btnGravar').textContent = m.gravando ? `■ Parar gravação ${m.tempoGrav}` : '● Gravar';
  $('#btnAr').classList.toggle('on', m.aoVivo);
  $('#btnAr').textContent = m.aoVivo ? `Encerrar transmissão · ${m.tempoAr}` : 'Iniciar transmissão';
  $('#destinos').innerHTML = m.destinos.filter(d => d.ligado).map(d => `<span class="dest ${d.ligado ? '' : 'off'}" title="${esc(d.estado)}${d.quedas ? ' · caiu ' + d.quedas + 'x' : ''}">
    <span class="dot" style="background:${corDest(d.estado)}"></span>${esc(d.nome)}${m.aoVivo ? ' · ' + esc(d.estado) + (d.kbps ? ' · ' + d.kbps + ' kbps' : '') : ''}</span>`).join('')
    || '<span class="dica">Nenhum destino ligado (Ajustes › Transmissão)</span>';
  $('#saidaInfo').textContent = (m.aoVivo || m.gravando) ? [nomeCod(m.codificador), m.kbps + ' kbps', m.perdidos ? m.perdidos + ' quadros perdidos' : '', m.gravando ? m.arquivo : '', m.parte ? `🎙 ${m.parte} à parte ${m.tempoParte}${m.nivelParte ? ' · som ' + m.nivelParte : ''}` : '', m.erro].filter(Boolean).join(' · ') : '';
  if (document.activeElement !== $('#ajGravarMomentos')) $('#ajGravarMomentos').checked = m.gravarMomentos !== false;
  if (document.activeElement !== $('#ajMomentosTelao')) $('#ajMomentosTelao').checked = !!m.momentosPeloTelao;
  $('#ajMomentosTelao').disabled = m.gravarMomentos === false;
  preencherSomMom();
  // (0.1.19) gravação automática: nunca / com a live / 1ª câmera / horário
  const modoGA = m.gravarAuto != null ? m.gravarAuto : (m.gravarComLive ? 'live' : '');
  if (document.activeElement !== $('#ajGravarAuto')) $('#ajGravarAuto').value = modoGA;
  if (document.activeElement !== $('#ajGravarAntes')) $('#ajGravarAntes').value = m.gravarAntes ?? 5;
  $('#ajGravarAntesL').hidden = modoGA !== 'horario';
  $('#ajGravarAutoInfo').textContent = {
    live: 'Liga quando você inicia a transmissão e para quando ela termina.',
    camera: 'Liga quando uma câmera vai para o Programa, de 15 min antes até 1h30 depois do horário da celebração (o da capa). Para com a live ou com o Encerramento 1 min no ar.',
    horario: `Liga ${m.gravarAntes ?? 5} min antes do horário da celebração (o da capa), mesmo sem live. Para com a live ou com o Encerramento 1 min no ar (no máximo 3 h depois).`,
  }[modoGA] || '';
  if (m.gravandoSozinho) $('#ajGravarAutoInfo').textContent = '⏺ Gravando agora porque ligou sozinha. ' + $('#ajGravarAutoInfo').textContent;
  if (document.activeElement !== $('#ajFazerEmPe')) $('#ajFazerEmPe').checked = m.fazerEmPe !== false;
  $('#ajVertical').textContent = m.vertical || '';
  if ($('#ctTrzEstado')) $('#ctTrzEstado').textContent = m.vertical || '';     // (0.1.26) o mesmo andamento na aba ✂ Cortes
  if (!m.aoVivo && !m.gravando && m.vertical && !/^✔/.test(m.vertical)) $('#saidaInfo').textContent = '📱 ' + m.vertical;
  const p = $('#pillSaida'); p.classList.toggle('vivo', m.aoVivo); p.lastElementChild.textContent = m.aoVivo ? 'AO VIVO ' + m.tempoAr : 'Fora do ar';
  // (0.1.31) o botão de gravar fica na linha do menu: "● Gravar" / "■ Gravando 00:15:26 · Parar" (faz o papel do aviso Gravando)
  $('#pillGrav').hidden = true;
  $('#btnGravarTopo').classList.toggle('on', m.gravando);
  $('#btnGravarTopo').textContent = m.gravando ? `■ Gravando ${m.tempoGrav} · Parar` : '● Gravar';
}
$('#btnJanelaSaida').onclick = () => enviar({ tipo: 'janelaSaida' });   // (0.1.33)
$('#btnGravar').onclick = $('#btnGravarTopo').onclick = () => {
  if (S.gravando && !confirm('Parar a gravação?')) return;
  enviar({ tipo: 'gravar', ligar: !S.gravando });
};
// (0.1.31) cópias na linha do menu: Iniciar/Encerrar transmissão e Entrar ao vivo no YouTube. Mostram o mesmo texto e
// estado do botão de baixo (aparecem e somem com ele) e o clique é o dele (com as mesmas perguntas)
$$('[data-espelho]').forEach(c => {
  const o = document.getElementById(c.dataset.espelho); if (!o) return;
  const copiar = () => {
    c.textContent = o.textContent; c.disabled = o.disabled; c.title = o.title;
    c.classList.toggle('on', o.classList.contains('on'));
    // escondido o botão ou o painel dele (ex.: o do YouTube só aparece com a live pronta)
    c.hidden = o.hidden || !!o.closest('[hidden]');
  };
  c.onclick = () => o.click();
  // data-so-botao: olha só o botão (o painel do 🎧 tem os medidores, que mudam o tempo todo)
  new MutationObserver(copiar).observe(c.hasAttribute('data-so-botao') ? o : (o.closest('.pn') || o), { subtree: true, attributes: true, childList: true, characterData: true });
  copiar();
});
// (0.1.31) o menu fica preso no topo: a altura dele vai para o CSS (as colunas do Ao vivo começam logo abaixo)
{
  const topo = document.querySelector('header');
  const medir = () => document.documentElement.style.setProperty('--topo', topo.offsetHeight + 'px');
  new ResizeObserver(medir).observe(topo); medir();
}
$('#btnAr').onclick = () => {
  if (S.aoVivo) { if (confirm('ENCERRAR a transmissão em todas as plataformas?')) enviar({ tipo: 'transmitir', ligar: false }); return; }
  const lig = (SC?.destinos || []).filter(d => d.ligado).map(d => d.nome);
  if (!lig.length) return $('#avisoSaida').textContent = 'Nenhum destino ligado. Ligue em Ajustes › Transmissão.';
  const yt = YT.conectado && YT.daHora?.doCast && !YT.daHora.autoInicio && lig.includes('YouTube')
    ? '\n\nYouTube: o sinal chega em TESTE (só vocês veem a prévia no Studio). Para pôr no ar, use "Entrar ao vivo no YouTube".' : '';
  if (confirm('Iniciar a transmissão para: ' + lig.join(', ') + '?' + yt)) enviar({ tipo: 'transmitir', ligar: true });
};

function renderAjSaida(m) {
  SC = m;
  $('#ajDestinos').innerHTML = m.destinos.map(d => `
    <div class="ajdest" data-id="${esc(d.id)}">
      <label class="nome"><input type="checkbox" data-c="ligado" ${d.ligado ? 'checked' : ''}>${esc(d.nome)}</label>
      <label class="c2">Servidor${d.tipo === 'instagram' ? ' (copie do Live Producer)' : ''}<input data-c="servidor" value="${esc(d.servidor)}" placeholder="rtmps://…" spellcheck="false"></label>
      <label class="c2">Chave da transmissão<input data-c="chave" type="password" autocomplete="off" placeholder="${d.chave ? 'guardada: ' + esc(d.chave) + ' (cole outra para trocar)' : 'cole a chave aqui'}"></label>
      <span class="linha"><button class="peq prim" data-a="salvar">Salvar</button>${d.chave ? '<button class="peq" data-a="apagar">Apagar chave</button>' : ''}</span>
    </div>`).join('');
  $('#ajKbps').value = String(m.kbps);
  if (!$('#ajKbps').value) { $('#ajKbps').insertAdjacentHTML('beforeend', `<option value="${m.kbps}">${m.kbps} kbps</option>`); $('#ajKbps').value = String(m.kbps); }
  $('#ajQualAuto').checked = m.qualidadeAuto !== false;
  $('#ajAltura').value = String(m.altura === 720 ? 720 : 1080);   // (0.1.25)
  $('#ajMesaAltura').value = String(m.mesaAltura === 720 ? 720 : 1080);   // (0.1.44)
  $('#ajMontagem').value = m.mesaMontagem === 'processador' ? 'processador' : 'placa';   // (0.1.45)
  $('#ajMontagem').title = $('#ajMontagem').title.replace(/ Agora: .*$/, '') + (m.montagemAgora ? ' Agora: ' + m.montagemAgora + '.' : '');
  $('#ajMesaAltura').title = $('#ajMesaAltura').title.replace(/ Agora: .*$/, '') + (m.mesaAgora && m.mesaAgora !== m.mesaAltura ? ` Agora: ${m.mesaAgora}p (muda ao abrir o Cast de novo).` : '');
  // (0.1.47) aviso visível: a escolha das cenas só vale ao reabrir, e a saída nunca é maior que as cenas montadas agora
  {
    const av = [], agora = m.mesaAgora || m.mesaAltura, saida = m.altura === 720 ? 720 : 1080;
    if (m.mesaAgora && m.mesaAgora !== m.mesaAltura) av.push(`As cenas estão sendo montadas em ${m.mesaAgora}p agora; ${m.mesaAltura}p passa a valer quando o Cast for fechado e aberto de novo (fora do ar).`);
    if (agora && saida > agora) av.push(`A saída está em ${saida}p, mas as cenas estão em ${agora}p: a live e a gravação saem em ${agora}p (o Cast só diminui a imagem, não aumenta).`);
    $('#ajMesaAviso').textContent = av.join(' ');
    $('#ajMesaAviso').hidden = !av.length;
  }
  // (0.1.40) a qualidade é do perfil deste computador (Casa / Igreja)
  $('#ajWebcamRes').value = m.webcamRes === '1920x1080' ? '1920x1080' : '1280x720';
  if (m.perfilQual) $('#ajQualPerfil').innerHTML = `Qualidade do perfil <b>${m.perfilQual === 'Igreja' ? '⛪ Igreja' : '🏠 Casa'}</b>: o que escolher aqui fica guardado nesse perfil (e vai pela nuvem). Ao trocar o perfil deste computador, a qualidade troca junto. A qualidade automática baixa só durante a live; na próxima vez volta a do perfil.`;
  renderCod();
  $('#ajPasta').value = m.pasta;
  $('#ajFfmpeg').textContent = m.temFfmpeg ? '' : 'Atenção: o FFmpeg não está na pasta do programa; sem ele não dá para gravar nem transmitir.';
}
function renderCod() {
  if (!SC) return;
  const lista = codTestados || ['h264_qsv', 'h264_nvenc', 'h264_amf', 'libopenh264', 'h264_mf'];
  $('#ajCod').innerHTML = `<option value="auto">Automático${SC.detectado ? ' (' + nomeCod(SC.detectado) + ')' : ''}</option>` + lista.map(c => `<option value="${c}">${nomeCod(c)}</option>`).join('');
  $('#ajCod').value = SC.codificador; if (!$('#ajCod').value) $('#ajCod').value = 'auto';
}
$('#ajDestinos').addEventListener('click', e => {
  const b = e.target.closest('[data-a]'); if (!b) return;
  const row = b.closest('.ajdest'), v = c => row.querySelector(`[data-c="${c}"]`);
  if (b.dataset.a === 'apagar') { if (confirm('Apagar a chave guardada deste destino?')) enviar({ tipo: 'salvarDestino', id: row.dataset.id, apagarChave: true }); return; }
  enviar({ tipo: 'salvarDestino', id: row.dataset.id, servidor: v('servidor').value, ligado: v('ligado').checked, chave: v('chave').value });
  v('chave').value = '';
});
$('#ajDestinos').addEventListener('change', e => {
  if (e.target.dataset.c !== 'ligado') return;
  enviar({ tipo: 'salvarDestino', id: e.target.closest('.ajdest').dataset.id, ligado: e.target.checked });
});
$('#ajKbps').onchange = $('#ajCod').onchange = $('#ajAltura').onchange = $('#ajMesaAltura').onchange = $('#ajMontagem').onchange = () => enviar({ tipo: 'salvarSaida', kbps: +$('#ajKbps').value, codificador: $('#ajCod').value, altura: +$('#ajAltura').value, mesaAltura: +$('#ajMesaAltura').value, mesaMontagem: $('#ajMontagem').value });
$('#ajQualAuto').onchange = e => enviar({ tipo: 'qualidadeAuto', on: e.target.checked });   // (0.1.23)
$('#ajWebcamRes').onchange = e => enviar({ tipo: 'webcamResolucao', res: e.target.value });   // (0.1.40)
// (0.1.37) equipamentos: lidos ao abrir o Cast e por este botão
$('#ajMarcaTeste').onchange = e => enviar({ tipo: 'marcaTeste', on: e.target.checked });   // (0.1.46)
$('#ajNdiSaida').onchange = e => { $('#ajNdiEstado').textContent = e.target.checked ? 'ligando…' : ''; enviar({ tipo: 'ndiSaida', on: e.target.checked }); };
$('#ajPerfil').onchange =e => enviar({ tipo: 'trocarPerfil', perfil: e.target.value });
$('#ajEquip').onclick = () => { $('#ajEquipLista').textContent = 'procurando…'; enviar({ tipo: 'procurarEquipamentos' }); };
function mostrarEquip(m) {
  const l = [];
  l.push('Câmeras USB: ' + (m.webcams?.length ? m.webcams.join(', ') : 'nenhuma'));
  l.push('Câmeras e telas pela rede (NDI): ' + (m.ndi?.length ? m.ndi.join(', ') : 'nenhuma encontrada (ou o NDI ainda está iniciando)'));
  if (m.faltam?.length) l.push('⚠ As cenas pedem, mas não estão aqui: ' + m.faltam.join(', '));
  $('#ajEquipLista').innerHTML = l.map(esc).join('<br>');
}
$('#btnTestarCod').onclick = () => { $('#ajCodInfo').textContent = 'testando…'; enviar({ tipo: 'testarCodificadores' }); };
// (MAT-0038) NVIDIA antiga no último driver: oferece o FFmpeg compatível (pergunta antes de baixar)
function renderCompat(c) {
  if (!c) return;
  const txt = c.baixando || c.estado ? (c.estado || 'baixando…') : c.resumo;
  $('#ajCompat').hidden = !txt;
  $('#ajCompatTxt').textContent = txt || '';
  $('#btnCompat').hidden = !(c.oferecer && !c.baixando);
}
$('#btnCompat').onclick = () => {
  if (!confirm('A placa NVIDIA deste computador já está no último driver que a NVIDIA lança para ela, e o FFmpeg do Cast pede um driver mais novo.\n\n' +
    'Baixar o codificador compatível (FFmpeg 8.1, cerca de 78 MB) do GitHub do MiguelAngelus Cast?\n\nO arquivo é conferido antes de usar e só a NVIDIA passa a usá-lo.')) return;
  $('#btnCompat').hidden = true; $('#ajCompat').hidden = false; $('#ajCompatTxt').textContent = 'começando o download…';
  enviar({ tipo: 'compatBaixar' });
};
$('#btnPasta').onclick = () => enviar({ tipo: 'escolherPasta' });
$('#btnAbrirPasta').onclick = () => enviar({ tipo: 'abrirPasta' });
$('#ajGravarMomentos').onchange = e => enviar({ tipo: 'gravarMomentos', on: e.target.checked });
$('#ajMomentosTelao').onchange = e => enviar({ tipo: 'momentosPeloTelao', on: e.target.checked });   // (MAT-0037)
// (0.1.42) som dos momentos gravados: a mistura do Cast ou uma entrada só para a gravação (Natal 25/12/2026: homilia quase muda
// com a imagem indo para o OBS). As entradas vêm da lista do Ajustes › Som (SOM.dispositivos).
function preencherSomMom() {
  const sel = $('#ajSomMom'), can = $('#ajSomMomCan'); if (!sel) return;
  const atual = S.somMomentos || '', canais = S.somMomentosCanais || '1,2';
  const ents = ((typeof SOM !== 'undefined' && SOM && SOM.dispositivos) || []).filter(d => d.id.startsWith('wasapi:'));
  if (document.activeElement !== sel) {
    sel.innerHTML = '<option value="">A mistura do Cast (a mesma da live)</option>' + ents.map(d => `<option value="${esc(d.id)}">Entrada: ${esc(d.nome)}</option>`).join('');
    sel.value = atual; if (sel.value !== atual) { sel.insertAdjacentHTML('beforeend', `<option value="${esc(atual)}">(não encontrada) ${esc(atual)}</option>`); sel.value = atual; }
  }
  const disp = ents.find(d => d.id === atual), n = Math.max(disp?.canais || 2, 2);
  $('#ajSomMomCanL').hidden = !atual;
  if (atual && document.activeElement !== can) {
    let ops = ''; for (let i = 1; i < n; i += 2) ops += `<option value="${i},${i + 1}">${i} e ${i + 1} (estéreo)</option>`;
    for (let i = 1; i <= n; i++) ops += `<option value="${i}">${i} (mono)</option>`;
    can.innerHTML = ops; can.value = canais; if (can.value !== canais) { can.insertAdjacentHTML('beforeend', `<option value="${esc(canais)}">${esc(canais)}</option>`); can.value = canais; }
  }
  $('#ajSomMomEst').textContent = [S.somMomentosEstado ? '· ' + S.somMomentosEstado : '', S.parte && S.nivelParte ? `· agora: ${S.nivelParte}` : ''].filter(Boolean).join(' ');
  if (document.activeElement !== $('#ajNivelarMom')) $('#ajNivelarMom').checked = S.nivelarMomentos !== false;
}
$('#ajSomMom').onchange = () => enviar({ tipo: 'somMomentos', fonte: $('#ajSomMom').value, canais: $('#ajSomMom').value ? ($('#ajSomMomCan').value || '1,2') : '' });
$('#ajSomMomCan').onchange = () => enviar({ tipo: 'somMomentos', fonte: $('#ajSomMom').value, canais: $('#ajSomMomCan').value });
$('#ajNivelarMom').onchange = e => enviar({ tipo: 'nivelarMomentos', on: e.target.checked });
$('#ajGravarAuto').onchange = e => enviar({ tipo: 'gravarAuto', modo: e.target.value });
$('#ajGravarAntes').onchange = e => { const v = Math.max(0, Math.min(60, Math.round(+e.target.value || 0))); enviar({ tipo: 'gravarAuto', antes: v }); };
$('#ajFazerEmPe').onchange = e => enviar({ tipo: 'fazerEmPe', on: e.target.checked });
$('#btnMomentos').onclick = () => enviar({ tipo: 'abrirMomentos' });
// "1:02:30", "25:10" ou "90" → segundos; vazio = -1
const seg = t => { t = (t || '').trim().replace(/[hm]/g, ':').replace(/s$/, ''); if (!t) return -1; const p = t.split(':').map(Number); return p.some(isNaN) ? NaN : p.reduce((a, v) => a * 60 + v, 0); };
// (0.1.27) a versão em pé de um vídeo do computador saiu do Ajustes: fica só na aba ✂ Cortes; o botão de lá leva até ela
$('#btnEmPeIr').onclick = () => {
  $('#dlgAjustes')?.close?.();
  $('nav [data-tela="cortes"]').click();
  $('#ctTrazer').open = true; $('#ctTrazer').scrollIntoView({ block: 'nearest' });
};
// (0.1.26, backlog 18) pela aba ✂ Cortes
$('#ctTrzBtn').onclick = () => {
  const ini = seg($('#ctTrzIni').value), fim = seg($('#ctTrzFim').value);
  if (isNaN(ini) || isNaN(fim)) return alert('Escreva o trecho como 25:10 ou 1:02:30 (ou deixe em branco).');
  enviar({ tipo: 'emPeArquivo', ini, fim, atraso: +$('#ctTrzAtraso').value || 0 });
};
// ---------- som ----------
let SOM = null; const pico = { E: -120, D: -120, tE: 0, tD: 0 };
const pct = db => Math.max(0, Math.min(100, (db + 60) / 60 * 100));     // -60 dB .. 0 dB
function barra(i, s, db, lado) {
  const agora = performance.now();
  if (db > pico[lado] || agora - pico['t' + lado] > 1500) { pico[lado] = db; pico['t' + lado] = agora; }
  for (const [ii, ss] of [[i, s]]) {
    const el = $('#' + ii), pk = $('#' + ss);
    if (el) el.style.clipPath = `inset(0 ${100 - pct(db)}% 0 0)`;
    if (pk) pk.style.left = `calc(${pct(pico[lado])}% - 2px)`;
  }
}
const fmtDb = v => v <= -100 ? '−∞' : (v > 0 ? '+' : '') + v.toFixed(0).replace('-', '−');
function renderNivel(m) {
  for (const suf of ['', '2']) { barra('vuE' + suf, 'pkE' + suf, m.pe, 'E'); barra('vuD' + suf, 'pkD' + suf, m.pd, 'D'); }
  const txt = m.estado !== 'ok' && m.estado !== 'sem som' ? m.estado : `pico ${fmtDb(Math.max(m.pe, m.pd))} dB`;
  $('#somDb').textContent = txt; $('#smDb2').textContent = txt;
  $('#somNome').textContent = m.nome; $('#somNome').title = m.nome;
  $('#somAviso').textContent = m.avisoMesa ? '⚠ ' + m.avisoMesa : '';
  // (0.1.22) volume automático da aux da live na mesa
  const al = m.auxLiveModo && m.auxLiveModo !== 'desligado' && m.auxLive;
  $('#somAuxLive').hidden = !al; $('#btnAuxTravar').hidden = !(m.auxLiveModo === 'automatico' || m.misturaModo === 'automatico');
  if (al) { $('#somAuxLive').textContent = '🎚 ' + m.auxLive; $('#somAuxLive').title = m.auxLiveAcao ? 'Última mudança: ' + m.auxLiveAcao : 'Nenhuma mudança ainda'; }
  $('#btnAuxTravar').classList.toggle('on', !!m.auxLiveTravado); $('#btnAuxTravar').textContent = m.auxLiveTravado ? '🔓 Destravar' : '🔒 Travar'; S.auxTravado = !!m.auxLiveTravado;
  if ($('#smAuxInfo') && 'auxAlimenta' in m) { $('#smAuxInfo').hidden = !m.auxAlimenta || !!m.auxBloqueio; $('#smAuxInfo').textContent = m.auxAlimenta ? 'ℹ ' + m.auxAlimenta + ' (o Cast mexe mesmo assim: a trava está desligada).' : ''; $('#smAuxBloq').hidden = !m.auxBloqueio; $('#smAuxBloq').textContent = m.auxBloqueio ? '⛔ ' + m.auxBloqueio + '.' : ''; }
  $('#somSnap').hidden = $('#btnSnapOk').hidden = $('#btnSnapUsar').hidden = !m.avisoSnap; if (m.avisoSnap) $('#somSnap').textContent = '🗂 ' + m.avisoSnap;
  const mx = m.misturaModo && m.misturaModo !== 'desligado' && m.mistura;
  $('#somMistura').hidden = !mx; if (mx) { $('#somMistura').textContent = '🎛 ' + m.mistura; $('#somMistura').title = m.misturaAcao ? 'Última: ' + m.misturaAcao : ''; }
  if ($('#smMixSit')) $('#smMixSit').textContent = mx ? m.mistura + (m.misturaAcao ? ' · última: ' + m.misturaAcao : '') : '';
  if ($('#smAuxSit')) $('#smAuxSit').textContent = al ? m.auxLive + (m.auxLiveAcao ? ' · última mudança: ' + m.auxLiveAcao : '') : '';
  const sg = v => (v >= 0 ? '+' : '−') + Math.abs(v).toFixed(0);
  const niv = [m.lufs > -70 ? 'volume ' + fmtDb(m.lufs) + ' LUFS' : '', m.niv ? 'nivelador ' + sg(m.nivGanho) + ' dB' : 'nivelador desligado', m.lim < -0.5 ? 'limitador ' + sg(m.lim) + ' dB' : '', m.atraso > 0 ? 'atraso ' + m.atraso + ' ms' : '', m.acab ? 'acabamento' + ((m.acabG || m.acabE || m.acabA) ? ' (eq ' + [['grave', m.acabG], ['embolado', m.acabE], ['agudo', m.acabA]].filter(x => x[1]).map(x => x[0] + ' ' + sg(x[1])).join(', ') + ')' : '') + (m.acabComp < -1 ? ' comp ' + sg(m.acabComp) + ' dB' : '') : '', m.abaixado ? '🎬 vídeo tocando: mesa abaixada' : ''].filter(Boolean).join(' · ');
  const nivTxt = m.estado === 'ok' ? niv : ''; $('#somNiv').textContent = nivTxt; $('#smNiv').textContent = nivTxt;
  $('#btnMudo').classList.toggle('on', m.mudo); $('#btnMudo').textContent = m.mudo ? 'MUDO (clique para voltar)' : 'Mudo';
  S.mudo = m.mudo;
  S.fone = !!m.fone; $('#btnFone').classList.toggle('on', S.fone); $('#btnFone').textContent = S.fone ? (S.igreja ? '🎧 Ouvindo a igreja' : '🎧 Ouvindo') : (S.igreja ? '🎧 Ouvir a igreja' : '🎧 Ouvir');
  // (0.1.7) o som que a cena do ar pede
  const sc = $('#somCena'); sc.textContent = m.cenaSom ? '🔊 ' + m.cenaSom : ''; sc.classList.toggle('erro', !!m.cenaMuda); sc.classList.toggle('dica', !m.cenaMuda);
}
$('#btnMudo').onclick = () => enviar({ tipo: 'mudo', ligado: !S.mudo });
// (0.1.26, backlog 20.1) 🎧 ouvir a transmissão neste computador
const AVISO_FONE = 'Vai tocar neste computador o som da transmissão (ou da igreja, se escolhido em Ajustes › Som).\n\nUse FONE: se as caixas da igreja estiverem ligadas aqui, o som volta pelos microfones (eco/microfonia).\n\nLigar?';
function ligarFone(ligar) {
  if (ligar && !confirm(AVISO_FONE)) { if ($('#smFone')) $('#smFone').checked = false; return; }
  enviar({ tipo: 'fone', ligado: ligar });     // a saída e o volume guardados (Ajustes › Som)
}
$('#btnFone').onclick = () => ligarFone(!S.fone);

function renderSomCfg(m) {
  SOM = m;
  $('#smPerfil').innerHTML = m.perfis.map(p => `<option value="${esc(p.id)}">${esc(p.nome)}</option>`).join('');
  $('#smPerfil').value = m.perfil;
  const grupos = [...new Set(m.dispositivos.map(d => d.grupo))];
  $('#smDisp').innerHTML = `<option value="">Sem som</option>` + grupos.map(g => `<optgroup label="${esc(g)}">` +
    m.dispositivos.filter(d => d.grupo === g).map(d => `<option value="${esc(d.id)}">${esc(d.nome)}${d.canais > 2 ? ' · ' + d.canais + ' canais' : ''}</option>`).join('') + '</optgroup>').join('');
  $('#smDisp').value = m.dispositivo; if ($('#smDisp').value !== m.dispositivo) $('#smDisp').insertAdjacentHTML('beforeend', `<option value="${esc(m.dispositivo)}">(não encontrada) ${esc(m.dispositivo)}</option>`), $('#smDisp').value = m.dispositivo;
  const disp = m.dispositivos.find(d => d.id === m.dispositivo);
  const n = Math.max(m.canaisEntrada || 0, disp?.canais || 0, 2), r = i => m.rotulos[i - 1] || ('Entrada ' + i);
  let ops = '';
  for (let i = 1; i < n; i += 2) ops += `<option value="${i},${i + 1}">${esc(r(i))} + ${esc(r(i + 1))} (estéreo)</option>`;
  for (let i = 1; i <= n; i++) ops += `<option value="${i}">${esc(r(i))} (mono)</option>`;
  $('#smCanais').innerHTML = ops; $('#smCanais').value = m.canais.join(',');
  $('#smGanho').value = m.ganho; $('#smGanhoTxt').textContent = (m.ganho > 0 ? '+' : '') + m.ganho + ' dB';
  const perfil = m.perfis.find(p => p.id === m.perfil);
  const sugerir = m.perfil === 'generico' && disp && m.perfis.find(p => p.reconhecer && disp.nome.toLowerCase().includes(p.reconhecer.toLowerCase()));
  $('#smAviso').textContent = sugerir ? `Esta entrada parece ser da ${sugerir.nome}: escolha o perfil dela em "Mesa de som".` : (perfil?.aviso || '');
  $('#smEstado').textContent = m.estado !== 'ok' && m.estado !== 'sem som' ? m.estado : '';
  $('#smRede').hidden = m.perfil !== 'ui24r';
  mostrarAtraso(m.atraso);
  // (0.1.26) 🎧
  $('#smFoneSaida').innerHTML = '<option value="">Saída padrão do Windows</option>' + (m.foneSaidas || []).map(d => `<option value="${esc(d.id)}">${esc(d.nome)}</option>`).join('');
  $('#smFoneSaida').value = m.foneSaida || ''; if ($('#smFoneSaida').value !== (m.foneSaida || '')) $('#smFoneSaida').value = '';
  $('#smFone').checked = !!m.foneLigado; S.fone = !!m.foneLigado;
  if (document.activeElement !== $('#smFoneVol')) { $('#smFoneVol').value = String(m.foneVolume ?? -6); }
  $('#smFoneVolTxt').textContent = (+$('#smFoneVol').value > 0 ? '+' : '') + $('#smFoneVol').value.replace('-', '−') + ' dB';
  $('#smFoneEstado').textContent = m.foneLigado ? '· ' + m.foneEstado : '';
  // (0.1.40, backlog 27) ouvir a live ou a igreja
  S.igreja = !!m.ouvirIgreja;
  $('#smOuvir').value = m.ouvirIgreja ? 'igreja' : 'live';
  const ents = (m.dispositivos || []).filter(d => d.id.startsWith('wasapi:'));
  $('#smIgrejaEnt').innerHTML = '<option value="">— escolha a entrada —</option>' + ents.map(d => `<option value="${esc(d.id)}">${esc(d.nome)}</option>`).join('');
  $('#smIgrejaEnt').value = m.ouvirIgrejaEntrada || '';
  preencherSomMom();   // (0.1.42) a lista de entradas também serve ao som dos momentos
  $('#smIgrejaL').hidden = $('#smIgrejaDica').hidden = !m.ouvirIgreja;
  $('#smIgrejaEst').textContent = m.ouvirIgreja && !m.ouvirIgrejaEntrada ? '⚠ Escolha a entrada: sem ela o 🎧 fica mudo.' : m.ouvirIgrejaEstado ? '· ' + m.ouvirIgrejaEstado : '';
  $('#btnFone').textContent = S.fone ? (S.igreja ? '🎧 Ouvindo a igreja' : '🎧 Ouvindo') : (S.igreja ? '🎧 Ouvir a igreja' : '🎧 Ouvir');
  $('#smAbaixar').checked = m.abaixar; $('#smAbaixarDb').value = String(m.abaixarDb); $('#smAbaixarDb').disabled = !m.abaixar; $('#smVolVideo').value = String(m.volumeVideo);
  $('#smAcab').checked = m.acabamento; for (const [id, k] of [['#smAcabG', 'acabGraves'], ['#smAcabEq', 'acabEq'], ['#smAcabComp', 'acabComp']]) { $(id).checked = m[k]; $(id).disabled = !m.acabamento; }
  $('#smNivelar').checked = m.nivelar; $('#smAlvo').value = String(m.alvo); $('#smAlvo').disabled = !m.nivelar;
  if (document.activeElement !== $('#smMesaIp')) $('#smMesaIp').value = m.mesaIp || '';
  const mexe = m.auxLiveModo === 'automatico';
  $('#smMesaEstado').textContent = !m.mesaIp ? 'opcional: traz os nomes dados na mesa e permite o volume automático da aux da live' : m.mesaEstado === 'conectada' ? '● conectada · ' + m.mesaModelo + (mexe ? ' · mexe só no fader da aux da live' : ' · só leitura') : m.mesaEstado;
  // (0.1.22) aux da live
  $('#smAuxLiveCx').hidden = m.perfil !== 'ui24r' || !m.mesaIp;
  const auxes = m.auxesMesa || [], sug = auxes.find(a => a.n === m.auxLiveSugerida);
  $('#smAuxLive').innerHTML = `<option value="0">Automática${sug ? ' (agora: AUX ' + sug.n + (sug.nome ? ' · ' + esc(sug.nome) : '') + ')' : m.auxLiveSugerida ? ' (agora: AUX ' + m.auxLiveSugerida + ')' : ''}</option>` +
    (auxes.length ? auxes : [...Array(10)].map((_, i) => ({ n: i + 1, nome: '' }))).map(a => `<option value="${a.n}">AUX ${a.n}${a.nome ? ' · ' + esc(a.nome) : ''}${a.matrix ? ' (como Matrix)' : ''}</option>`).join('');
  $('#smAuxLive').value = String(m.auxLive || 0); $('#smAuxModo').value = m.auxLiveModo || 'desligado';
  $('#smAuxAlvo').value = String(m.auxLiveAlvo ?? -12); $('#smAuxLimite').value = String(m.auxLiveLimite ?? 10);
  $('#smAuxModo').disabled = !m.mesaPodeControlar && m.auxLiveModo === 'desligado';
  $('#smTravarMtz').checked = !!m.travarMatrizes;
  $('#smAuxInfo').hidden = !m.auxAlimenta || !!m.auxBloqueio; $('#smAuxInfo').textContent = m.auxAlimenta ? 'ℹ ' + m.auxAlimenta + ' (o Cast mexe mesmo assim: a trava está desligada).' : '';
  $('#smAuxBloq').hidden = !m.auxBloqueio; $('#smAuxBloq').textContent = m.auxBloqueio ? '⛔ ' + m.auxBloqueio + '.' : '';
  $('#smMixModo').value = m.misturaModo || 'desligado'; $('#smMixFala').checked = m.misturaFala; $('#smMixFalaDb').value = String(m.misturaFalaDb);
  $('#smMixLimiar').value = String(m.misturaLimiar); $('#smMixEq').checked = m.misturaEquilibrio; $('#smMixVozes').value = String(m.misturaVozes); $('#smMixLembrar').checked = m.misturaLembrar;
  $('#smSnapAviso').checked = m.avisoSnapshot;
  $('#smSnapLista').innerHTML = (m.snapshots || []).length ? (m.snapshots.map(s => `<div class="linha" style="gap:8px;align-items:center"><span>${esc(s.descricao)} → <b>${esc(s.cena)}</b></span><button class="peq" data-snapesquecer="${esc(s.chave)}" title="Esquecer">✕</button></div>`).join('')) : '<span class="dica">Nenhuma celebração aprendida ainda.</span>';
  const PAPEIS = [['fala', '🎤 fala'], ['voz', '🎵 voz'], ['instrumento', '🎸 instrumento'], ['fora', '— não mexer']];
  $('#smMixCanais').innerHTML = (m.canaisMesa || []).filter(c => c.nome.trim()).map(c => `<label class="c2" style="flex:0 0 190px">${c.n} · ${esc(c.nome)}${c.envio ? '' : ' <span class="dica">(sem envio)</span>'}<select data-papel="${esc(c.nome)}">${PAPEIS.map(([v, r]) => `<option value="${v}"${v === c.papel ? ' selected' : ''}>${r}</option>`).join('')}</select></label>`).join('') || '<span class="dica">conecte a mesa para ver os canais</span>';
}
const salvarSom = extra => enviar({ tipo: 'salvarSom', dispositivo: $('#smDisp').value, canais: $('#smCanais').value.split(',').map(Number), ganho: +$('#smGanho').value, perfil: $('#smPerfil').value, ...extra });
$('#smDisp').onchange = () => { $('#smCanais').value = '1,2'; salvarSom(); };
$('#smCanais').onchange = $('#smPerfil').onchange = () => salvarSom();
$('#smGanho').oninput = () => { const g = +$('#smGanho').value; $('#smGanhoTxt').textContent = (g > 0 ? '+' : '') + g + ' dB'; salvarSom({ soGanho: true }); };
$('#smNivelar').onchange = () => salvarSom({ soGanho: true, nivelar: $('#smNivelar').checked });
$('#smAcab').onchange = () => salvarSom({ soGanho: true, acabamento: $('#smAcab').checked });
$('#smAcabG').onchange = () => salvarSom({ soGanho: true, acabGraves: $('#smAcabG').checked });
$('#smAcabEq').onchange = () => salvarSom({ soGanho: true, acabEq: $('#smAcabEq').checked });
$('#smAcabComp').onchange = () => salvarSom({ soGanho: true, acabComp: $('#smAcabComp').checked });
$('#smAlvo').onchange = () => salvarSom({ soGanho: true, alvo: +$('#smAlvo').value });
function mostrarAtraso(v) { $('#smAtrasoTxt').textContent = v + ' ms'; $('#smAtraso').value = Math.min(v, 1000); if (document.activeElement !== $('#smAtrasoN')) $('#smAtrasoN').value = v; }
function mudarAtraso(v) { v = Math.max(0, Math.min(2000, Math.round(+v / 10) * 10 || 0)); mostrarAtraso(v); salvarSom({ soGanho: true, atraso: v }); }
$('#smAtraso').oninput = () => mudarAtraso($('#smAtraso').value);
$('#smAtrasoN').onchange = () => mudarAtraso($('#smAtrasoN').value);
$('#btnAtrasoMenos').onclick = () => mudarAtraso(+$('#smAtrasoN').value - 10);
$('#btnAtrasoMais').onclick = () => mudarAtraso(+$('#smAtrasoN').value + 10);
$('#smFone').onchange = () => ligarFone($('#smFone').checked);
$('#smOuvir').onchange = () => enviar({ tipo: 'fone', igreja: $('#smOuvir').value === 'igreja' });   // (0.1.40, backlog 27)
$('#smIgrejaEnt').onchange = () => enviar({ tipo: 'fone', igrejaEntrada: $('#smIgrejaEnt').value });
$('#smFoneSaida').onchange = () => enviar({ tipo: 'fone', saida: $('#smFoneSaida').value || '' });   // ligado: religa na outra saída
$('#smFoneVol').oninput = () => { const v = +$('#smFoneVol').value; $('#smFoneVolTxt').textContent = (v > 0 ? '+' : '') + String(v).replace('-', '−') + ' dB'; enviar({ tipo: 'fone', soVolume: true, volume: v }); };
$('#smAbaixar').onchange = () => salvarSom({ soGanho: true, abaixar: $('#smAbaixar').checked });
$('#smAbaixarDb').onchange = () => salvarSom({ soGanho: true, abaixarDb: +$('#smAbaixarDb').value });
$('#smVolVideo').onchange = () => salvarSom({ soGanho: true, volumeVideo: +$('#smVolVideo').value });
$('#btnSmMesa').onclick = () => salvarSom({ mesaIp: $('#smMesaIp').value });
$('#smAuxLive').onchange = () => salvarSom({ soGanho: true, auxLive: +$('#smAuxLive').value });
$('#smAuxModo').onchange = () => {
  const v = $('#smAuxModo').value;
  if (v === 'automatico' && !confirm('O Cast vai mexer no fader da aux da live na mesa (só nele), durante a transmissão, para o som não estourar nem ficar baixo.\n\nSe alguém mexer nesse fader na mesa, o Cast respeita. Para parar na hora, use 🔒 Travar no Ao vivo.\n\nLigar?')) { $('#smAuxModo').value = SOM?.auxLiveModo || 'desligado'; return; }
  salvarSom({ soGanho: true, auxLiveModo: v });
};
$('#smAuxAlvo').onchange = () => salvarSom({ soGanho: true, auxLiveAlvo: +$('#smAuxAlvo').value });
$('#smAuxLimite').onchange = () => salvarSom({ soGanho: true, auxLiveLimite: +$('#smAuxLimite').value });
$('#smMixModo').onchange = () => {
  const v = $('#smMixModo').value;
  if (v === 'automatico' && !confirm('O Cast vai mexer nos ENVIOS dos canais para a aux da live (só para ela), durante a transmissão: equilibrar vozes e instrumentos (e, se ligado, abaixar os instrumentos quando alguém fala sem cantor). As vozes nunca são mexidas.\n\nNada muda nas caixas da igreja nem nos retornos. Ao travar, desligar ou fechar o Cast, os envios voltam como estavam.\n\nLigar?')) { $('#smMixModo').value = SOM?.misturaModo || 'desligado'; return; }
  salvarSom({ soGanho: true, misturaModo: v });
};
$('#smMixFala').onchange = () => salvarSom({ soGanho: true, misturaFala: $('#smMixFala').checked });
$('#smMixFalaDb').onchange = () => salvarSom({ soGanho: true, misturaFalaDb: +$('#smMixFalaDb').value });
$('#smMixLimiar').onchange = () => salvarSom({ soGanho: true, misturaLimiar: +$('#smMixLimiar').value });
$('#smMixEq').onchange = () => salvarSom({ soGanho: true, misturaEquilibrio: $('#smMixEq').checked });
$('#smMixVozes').onchange = () => salvarSom({ soGanho: true, misturaVozes: +$('#smMixVozes').value });
$('#smMixLembrar').onchange = () => salvarSom({ soGanho: true, misturaLembrar: $('#smMixLembrar').checked });
$('#smMixCanais').addEventListener('change', e => { const s = e.target.closest('select[data-papel]'); if (s) salvarSom({ soGanho: true, papel: { nome: s.dataset.papel, papel: s.value } }); });
$('#smTravarMtz').onchange = () => salvarSom({ soGanho: true, travarMatrizes: $('#smTravarMtz').checked });
$('#smSnapAviso').onchange = () => salvarSom({ soGanho: true, avisoSnapshot: $('#smSnapAviso').checked });
$('#smSnapLista').addEventListener('click', e => { const b = e.target.closest('[data-snapesquecer]'); if (b) enviar({ tipo: 'snapEsquecer', chave: b.dataset.snapesquecer }); });
$('#btnSnapOk').onclick = () => enviar({ tipo: 'snapDispensar' });
$('#btnSnapUsar').onclick = () => enviar({ tipo: 'snapUsarAtual' });
$('#btnAuxTravar').onclick = () => enviar({ tipo: 'auxLiveTravar', ligado: !S.auxTravado });
$('#btnSmLista').onclick = () => enviar({ tipo: 'pedirSom' });
// ---------- câmera que segue (rastreio) ----------
const RT = { real: false };
function renderRastreio(m) {
  if (m.erro) $('#rtErro').textContent = m.erro;
  if (!m.aberto) return;
  Object.assign(RT, m);
  if (m.img) $('#rtImg').src = m.img;
  $('#rtInfo').textContent = [m.l1, m.l2, m.l3].filter(Boolean).join('\n') || '—';
  $('#rtEvento').textContent = m.evento ? 'Câmera: ' + m.evento : '';
  const b = $('#rtReal'); b.classList.toggle('on', m.real); b.textContent = 'Mover a câmera de verdade: ' + (m.real ? 'LIGADO' : 'DESLIGADO');
  $('#rtSeguir').checked = m.seguir; $('#rtAnalisar').checked = m.analisar;
  $('#rtCadastrar').textContent = m.coletando > 0 ? `Cadastrando… (${m.coletando})` : m.cadastrado ? 'Cadastrar de novo' : 'Cadastrar rosto';
  const sel = $('#rtFonte');
  if (document.activeElement !== sel) {
    const atual = sel.value || m.fonte || m.cfg?.fonte || '';
    const lista = [...new Set([...(m.fontes || []), ...(atual ? [atual] : [])])];
    const html = lista.length ? lista.map(n => `<option value="${esc(n)}">${esc(n)}${n === m.fonte ? ' (conectada)' : ''}</option>`).join('') : '<option value="">procurando câmeras NDI…</option>';
    if (sel.dataset.h !== html) { sel.innerHTML = html; sel.dataset.h = html; }
    if (atual) sel.value = atual;
  }
  if (m.cfg) {
    $('#rtIp').value = m.cfg.Ip; $('#rtPorta').value = m.cfg.Porta; $('#rtPan').value = m.cfg.Pan; $('#rtTilt').value = m.cfg.Tilt;
    $('#rtZona').value = m.cfg.Zona; $('#rtInverter').checked = m.cfg.Inverter; $('#rtLeve').checked = m.cfg.Leve;
  }
  // Ao vivo: linha do rastreio com o PARAR sempre à mão
  $('#rtVivo').hidden = false;
  $('#rtVivoTxt').textContent = (m.real ? 'MOVENDO A CÂMERA · ' : 'simulação · ') + (m.coletando > 0 ? 'cadastrando…' : (m.l2 || '').replace(/\s+\[rosto.*$/, '')) + (m.fonte ? ' · ' + m.fonte : '');
}
$('#rtReal').onclick = () => {
  if (!RT.real && !confirm('Ligar o movimento da câmera de verdade (' + $('#rtIp').value + ')?')) return;
  enviar({ tipo: 'rtReal', sim: !RT.real });
};
$('#rtParar').onclick = $('#rtVivoParar').onclick = () => enviar({ tipo: 'rtParar' });
$('#rtAtualizar').onclick = () => enviar({ tipo: 'rtAtualizar' });
$('#rtConectar').onclick = () => { if ($('#rtFonte').value) enviar({ tipo: 'rtConectar', fonte: $('#rtFonte').value, leve: $('#rtLeve').checked }); };
$('#rtCadastrar').onclick = () => enviar({ tipo: 'rtCadastrar' });
$('#rtApagar').onclick = () => enviar({ tipo: 'rtApagar' });
$('#rtSeguir').onchange = () => enviar({ tipo: 'rtSeguir', sim: $('#rtSeguir').checked });
$('#rtAnalisar').onchange = () => enviar({ tipo: 'rtAnalisar', sim: $('#rtAnalisar').checked });
const rtAjustes = () => enviar({ tipo: 'rtAjustes', pan: +$('#rtPan').value, tilt: +$('#rtTilt').value, zona: +$('#rtZona').value, inverter: $('#rtInverter').checked, ip: $('#rtIp').value, porta: +$('#rtPorta').value });
['#rtPan', '#rtTilt', '#rtZona', '#rtInverter', '#rtIp', '#rtPorta'].forEach(s => $(s).onchange = rtAjustes);
$('#rtTeste').onclick = () => enviar({ tipo: 'rtTeste' });
$('#rtPasta').onclick = () => enviar({ tipo: 'rtPasta' });
$('#rtPacote').onclick = () => enviar({ tipo: 'rtPacote' });
$('#rtImg').addEventListener('click', e => {
  const im = e.currentTarget, r = im.getBoundingClientRect();
  if (!im.naturalWidth) return;
  const esc2 = Math.min(r.width / im.naturalWidth, r.height / im.naturalHeight), w = im.naturalWidth * esc2, h = im.naturalHeight * esc2;
  const x = (e.clientX - r.left - (r.width - w) / 2) / w, y = (e.clientY - r.top - (r.height - h) / 2) / h;
  if (x >= 0 && x <= 1 && y >= 0 && y <= 1) enviar({ tipo: 'rtToque', x, y });
});

// ---------- ajustes: seções ----------
const NOMES_SEC = { aparencia: 'Aparência', capa: 'Capa da live', joystick: 'Joysticks', rede: 'Rede e internet', miguel: 'MiguelAngelus e celulares', backup: 'Backup e sobre' };
function abrirSecao(sec) {
  $$('#ajNav [data-sec]').forEach(b => b.classList.toggle('sel', b.dataset.sec === sec));
  const tem = !!document.querySelector(`.ajcorpo > [data-sec="${sec}"]`);
  $$('.ajcorpo > [data-sec]').forEach(d => d.hidden = d.dataset.sec !== (tem ? sec : 'em-breve'));
  if (!tem) { $('#ajBreveNome').textContent = NOMES_SEC[sec] || sec; $('#ajBreveTxt').textContent = 'Esta seção do protótipo ainda está sendo construída.'; }
  if (sec === 'cameras') { enviar({ tipo: 'camPedir' }); }
  if (sec === 'capa') enviar({ tipo: 'capaPedir', modo: CP.modo });
  if (sec === 'rede' || sec === 'miguel') enviar({ tipo: 'redePedir' });
  if (sec === 'transmissao') enviar({ tipo: 'ytPedir' });
  if (sec === 'backup') { enviar({ tipo: 'sobrePedir' }); enviar({ tipo: 'nuvemPedir' }); }
  if (sec === 'aparencia') renderAparencia();
  try { localStorage.setItem('cast.secAj', sec); } catch {}
}
$('#ajNav').addEventListener('click', e => { const b = e.target.closest('[data-sec]'); if (b) abrirSecao(b.dataset.sec); });
// a seção lembrada só abre depois que o arquivo inteiro carregou (as seções do fim do arquivo ainda não existem aqui)
setTimeout(() => { let s = 'som'; try { s = localStorage.getItem('cast.secAj') || 'som'; } catch {} abrirSecao(s); }, 0);

// ---------- câmeras e PTZ (os comandos VISCA são os mesmos do MiguelAngelus, ptz.js) ----------
const CAM = { lista: [], fontes: [], sel: null, vel: 0.5, mov: '' };
const PORTAS_PTZ = { 'visca-ip': 52381, udp: 1259, tcp: 5678 };
const camAtual = () => CAM.lista.find(c => c.Id === CAM.sel);
// (0.1.31) a fonte da cena que mostra a câmera: NDI (rede) ou webcam:NOME (USB)
function specCam(c) { return (c?.Fonte || '').startsWith('webcam:') ? c.Fonte : 'ndi:' + (c?.Fonte || ''); }
const camUsb = c => c?.Protocolo === 'uvc';
const ptzEnviar = (c, bytes) => c && c.Ip && enviar({ tipo: 'ptz', id: c.Id, bytes });
function ptzMover(c, dx, dy, forca = 0.5) {
  const vp = Math.max(1, Math.min(0x18, Math.round(1 + forca * 0x17))), vt = Math.max(1, Math.min(0x14, Math.round(1 + forca * 0x13)));
  ptzEnviar(c, [0x81, 0x01, 0x06, 0x01, vp, vt, dx < 0 ? 1 : dx > 0 ? 2 : 3, dy < 0 ? 1 : dy > 0 ? 2 : 3, 0xFF]);
}
const ptzParar = c => ptzEnviar(c, [0x81, 0x01, 0x06, 0x01, 0x08, 0x08, 0x03, 0x03, 0xFF]);
const ptzZoom = (c, z, vel = 4) => { const v = Math.max(0, Math.min(7, vel)); ptzEnviar(c, [0x81, 0x01, 0x04, 0x07, z > 0 ? 0x20 + v : z < 0 ? 0x30 + v : 0, 0xFF]); };
const ptzHome = c => ptzEnviar(c, [0x81, 0x01, 0x06, 0x04, 0xFF]);
const ptzIrPara = (c, n) => ptzEnviar(c, [0x81, 0x01, 0x04, 0x3F, 0x02, n & 0x7F, 0xFF]);

function renderCameras(m) {
  if (m.lista) CAM.lista = m.lista;
  if (m.fontes) CAM.fontes = m.fontes;
  if (m.webcams) CAM.webcams = m.webcams;
  if (!CAM.sel || !camAtual()) CAM.sel = CAM.lista[0]?.Id || null;
  $('#camLista').innerHTML = CAM.lista.map(c => `<button class="mo ${c.Id === CAM.sel ? 'sel' : ''}" data-cam="${esc(c.Id)}"><span>📷 ${esc(c.Nome)}<small>${camUsb(c) ? (c.Ip ? 'USB · PTZ' : 'USB · sem motor') : c.Ip ? esc(c.Ip) : '⚠ falta o IP'} ·${c.Posicoes.length} posições</small></span></button>`).join('')
    || '<p class="dica">Nenhuma câmera ainda.</p>';
  const c = camAtual(); $('#camEdit').hidden = !c;
  if (!c) return;
  if (!m.soPosicoes) {
    $('#camNome').value = c.Nome; $('#camIp').value = c.Ip; $('#camPorta').value = c.Porta; $('#camProto').value = c.Protocolo;
    const fontes = [...new Set([...(CAM.fontes || []), ...(c.Fonte && !c.Fonte.startsWith('webcam:') ? [c.Fonte] : [])])];
    const usbs = [...new Set([...(CAM.webcams || []).map(n => 'webcam:' + n), ...(c.Fonte?.startsWith('webcam:') ? [c.Fonte] : [])])];
    $('#camFonte').innerHTML = '<option value="">— sem imagem —</option>' + (fontes.length ? '<optgroup label="Na rede (NDI)">' + fontes.map(f => `<option value="${esc(f)}">${esc(f)}</option>`).join('') + '</optgroup>' : '')
      + (usbs.length ? '<optgroup label="Câmera USB neste computador">' + usbs.map(f => `<option value="${esc(f)}">🎥 ${esc(f.slice(7))}</option>`).join('') + '</optgroup>' : '');
    $('#camFonte').value = c.Fonte || '';
    camModoUsb();
  }
  if (camUsb(c) && CAM.uvcPedido !== c.Id) { CAM.uvcPedido = c.Id; $('#camUvcCorpo').innerHTML = '<span class="dica">lendo a câmera…</span>'; enviar({ tipo: 'uvcLer', id: c.Id }); }
  $('#camUvc').hidden = !camUsb(c);
  $('#camPtz').hidden = !c.Ip; $('#camSemIp').hidden = !!c.Ip;
  $('#camInvX').checked = !!c.InverterX; $('#camInvY').checked = !!c.InverterY;
  $('#camSemIp').textContent = camUsb(c) ? 'Esta câmera USB não tem motor (só imagem): o controle PTZ não aparece. Os ajustes de imagem estão logo abaixo.' : '⚠ Falta o IP: sem ele a câmera não se move (posições, roteiro e rastreio). Escolha a imagem NDI e o Cast preenche sozinho, ou digite o IP e salve.';
  if (!camUsb(c)) $('#camSemIp').style.color = 'var(--av)'; else $('#camSemIp').style.color = '';
  const pos = c.Posicoes.slice().sort((a, b) => a.N - b.N);
  $('#camNPos').textContent = `(${pos.length})`;
  $('#camPos').innerHTML = pos.map(p => `<span class="ptz-p"><button data-ptzir="${p.N}" title="Posição nº ${p.N} da câmera">📍 ${esc(p.Nome)}</button><button class="ptz-x ptz-ren" data-ptzren="${p.N}" title="Trocar o nome">✎</button><button class="ptz-x ptz-del" data-ptzdel="${p.N}" title="Tirar da lista (a câmera continua com ela)">✕</button></span>`).join('') || '<span class="dica">Nenhuma posição na lista.</span>';
}
const camMsg = t => { $('#camMsg').textContent = t; clearTimeout(CAM.tMsg); CAM.tMsg = setTimeout(() => $('#camMsg').textContent = '', 8000); };
$('#camLista').addEventListener('click', e => { const b = e.target.closest('[data-cam]'); if (b) { CAM.sel = b.dataset.cam; renderCameras({}); } });
$('#btnNovaCam').onclick = () => enviar({ tipo: 'camNova' });
$('#btnCamNdi').onclick = () => enviar({ tipo: 'camPedir', ndi: true });
// (0.1.12) "F2.DP (NDI HX2, 192.168.100.190)": o IP vem do nome da imagem NDI, se o campo está vazio
const ipDoNdi = f => (/\((?:[^()]*?[,\s])?(\d{1,3}(?:\.\d{1,3}){3})(?::\d+)?\)\s*$/.exec(f || '') || [])[1] || '';
// (0.1.31) câmera USB: some IP, porta e conexão; o motor vai pelo cabo
function camModoUsb() { const usb = ($('#camFonte').value || '').startsWith('webcam:'); $$('#camEdit .so-rede').forEach(e => e.hidden = usb); $$('#camEdit .so-usb').forEach(e => e.hidden = !usb); }
$('#camFonte').addEventListener('change', camModoUsb);
$('#camFonte').addEventListener('change', () => { const ip = ipDoNdi($('#camFonte').value); if (ip && !$('#camIp').value.trim()) { $('#camIp').value = ip; camMsg('IP ' + ip + ' tirado do nome da imagem NDI. Confira e salve.'); } });
$('#camProto').onchange = () => { $('#camPorta').value = PORTAS_PTZ[$('#camProto').value]; };
$('#btnCamSalvar').onclick = () => {
  const c = camAtual(); if (!c) return;
  CAM.uvcPedido = null;
  enviar({ tipo: 'camSalvar', id: c.Id, nome: $('#camNome').value.trim() || 'Câmera', fonte: $('#camFonte').value, ip: $('#camIp').value.trim(), porta: +$('#camPorta').value || PORTAS_PTZ[$('#camProto').value], protocolo: $('#camProto').value });
  camMsg('Câmera salva.');
};
$('#btnCamApagar').onclick = () => { const c = camAtual(); if (c && confirm(`Apagar a câmera "${c.Nome}" do Cast? (As posições continuam gravadas na própria câmera.)`)) enviar({ tipo: 'camApagar', id: c.Id }); };
$('#camVel').oninput = () => CAM.vel = +$('#camVel').value;
$('#camInvX').onchange = $('#camInvY').onchange = () => { const c = camAtual(); if (!c) return; enviar({ tipo: 'camInverter', id: c.Id, x: $('#camInvX').checked, y: $('#camInvY').checked }); camMsg(`${c.Nome}: esquerda/direita ${$('#camInvX').checked ? 'INVERTIDA' : 'normal'}, cima/baixo ${$('#camInvY').checked ? 'INVERTIDO' : 'normal'}.`); };
$('#camPtz').addEventListener('pointerdown', e => {
  const c = camAtual(), m = e.target.closest('[data-ptzmov]'), z = e.target.closest('[data-ptzzoom]');
  if (!c || (!m && !z)) return;
  e.preventDefault(); e.target.setPointerCapture?.(e.pointerId);
  if (m) { const [dx, dy] = m.dataset.ptzmov.split(',').map(Number); ptzMover(c, dx, dy, CAM.vel); CAM.mov = 'mov'; }
  if (z) { ptzZoom(c, +z.dataset.ptzzoom, Math.round(CAM.vel * 7)); CAM.mov = 'zoom'; }
});
const pararPad = () => { const c = camAtual(); if (!c || !CAM.mov) return; if (CAM.mov === 'zoom') ptzZoom(c, 0); else ptzParar(c); CAM.mov = ''; };
addEventListener('pointerup', pararPad); addEventListener('pointercancel', pararPad); addEventListener('blur', pararPad);
$('#camPtz').addEventListener('click', e => {
  const c = camAtual(); if (!c) return;
  const b = e.target.closest('[data-ptz],[data-ptzir],[data-ptzren],[data-ptzdel]'); if (!b) return;
  if (b.dataset.ptz === 'home') ptzHome(c);
  else if (b.dataset.ptzir) { ptzIrPara(c, +b.dataset.ptzir); camMsg(`${c.Nome} indo para "${c.Posicoes.find(p => p.N === +b.dataset.ptzir)?.Nome}".`); }
  else if (b.dataset.ptzren) {
    const p = c.Posicoes.find(x => x.N === +b.dataset.ptzren); const nome = (prompt(`Nome da posição nº ${p.N} (ex.: Altar, Ambão, Coral, Geral):`, p.Nome) || '').trim();
    if (nome && nome !== p.Nome) enviar({ tipo: 'camPosRenomear', id: c.Id, n: p.N, nome });
  } else if (b.dataset.ptzdel) {
    const p = c.Posicoes.find(x => x.N === +b.dataset.ptzdel);
    if (confirm(`Tirar a posição "${p.Nome}" da lista? (A câmera continua com ela gravada.)`)) enviar({ tipo: 'camPosTirar', id: c.Id, n: p.N });
  }
});
$('#btnCamGuardar').onclick = () => {
  const c = camAtual(); if (!c) return;
  const usados = new Set(c.Posicoes.map(p => p.N)); let n = 20; while (usados.has(n) || (n >= 95 && n <= 99)) n++;
  if (n > 127) return camMsg('A câmera não tem mais números livres para posições.');
  const nome = (prompt(camUsb(c) ? `Guardar no Cast a posição em que a câmera USB está agora (pan, tilt e zoom).\n\nNome desta posição (ex.: Altar, Ambão, Coral, Geral):` : `Gravar NA CÂMERA a posição em que ela está agora, no nº ${n}.\n(As posições que já estavam na câmera, como as do OBS, não são tocadas.)\n\nNome desta posição (ex.: Altar, Ambão, Coral, Geral):`) || '').trim();
  if (nome) enviar({ tipo: 'camPosGuardar', id: c.Id, nome });
};
$('#btnCamTrazer').onclick = () => {
  const c = camAtual(); if (!c) return;
  const r = prompt('Quais posições já estão gravadas na câmera (por exemplo, pelo OBS)?\nElas entram na lista só para chamar — nada é gravado na câmera. Depois, ✎ troca o nome.\n\nNúmeros (ex.: 0-15 ou 1, 2, 5):', '0-15');
  if (!r) return;
  const nums = new Set();
  for (const parte of r.split(/[,;\s]+/).filter(Boolean)) {
    const m = /^(\d+)(?:-(\d+))?$/.exec(parte);
    if (!m) return camMsg(`Não entendi "${parte}". Use, por exemplo, 0-15 ou 1, 2, 5.`);
    for (let k = +m[1]; k <= +(m[2] ?? m[1]) && k <= 127; k++) nums.add(k);
  }
  enviar({ tipo: 'camPosTrazer', id: c.Id, nums: [...nums] });
};

// (0.1.31) ajustes de imagem da câmera USB (o Windows guarda na câmera; valem também no OBS e no Meet)
function renderUvc(m) {
  const c = camAtual(); if (!c || m.id !== c.Id) return;
  const i = m.info || {};
  if (i.erro && !(i.extras || []).length) { $('#camUvcCorpo').innerHTML = `<span class="dica" style="color:var(--av)">${esc(i.erro)}</span>`; return; }
  $('#camUvcCorpo').innerHTML = (i.extras || []).map(x => `<span>${esc(x.nome)}</span>
    <input type="range" min="${x.min}" max="${x.max}" step="${x.passo}" value="${x.valor}" data-uvc="${x.id}" ${x.auto ? 'disabled' : ''}>
    ${x.podeAuto ? `<label class="dica"><input type="checkbox" data-uvcauto="${x.id}" ${x.auto ? 'checked' : ''}> automático</label>` : '<span></span>'}
    <button class="peq" data-uvcpad="${x.id}" title="Voltar ao padrão da câmera">↺</button>`).join('') || '<span class="dica">Esta câmera não informa ajustes de imagem.</span>';
}
$('#camUvcCorpo').addEventListener('change', e => {
  const c = camAtual(); if (!c) return;
  const r = e.target.closest('[data-uvc]'), a = e.target.closest('[data-uvcauto]');
  if (r) enviar({ tipo: 'uvcAjustar', id: c.Id, extra: r.dataset.uvc, valor: +r.value, auto: false });
  if (a) { const rr = $(`#camUvcCorpo [data-uvc="${a.dataset.uvcauto}"]`); enviar({ tipo: 'uvcAjustar', id: c.Id, extra: a.dataset.uvcauto, valor: rr ? +rr.value : null, auto: a.checked }); }
});
$('#camUvcCorpo').addEventListener('click', e => { const b = e.target.closest('[data-uvcpad]'), c = camAtual(); if (b && c) enviar({ tipo: 'uvcAjustar', id: c.Id, extra: b.dataset.uvcpad, acao: 'padrao' }); });

// câmera que segue: escolher uma câmera da lista preenche a imagem (NDI), o IP e a porta
function renderRtCameras() {
  const sel = $('#rtCamera'); if (!sel) return;
  const atual = sel.value;
  sel.innerHTML = CAM.lista.length ? CAM.lista.map(c => `<option value="${esc(c.Id)}">${esc(c.Nome)}${c.Ip ? ' · ' + esc(c.Ip) : ''}</option>`).join('') : '<option value="">cadastre em Ajustes › Câmeras</option>';
  if (atual && CAM.lista.some(c => c.Id === atual)) sel.value = atual;
}
$('#rtUsarCamera').onclick = () => { if ($('#rtCamera').value) enviar({ tipo: 'rtUsarCamera', id: $('#rtCamera').value, leve: $('#rtLeve').checked }); };

// ---------- roteiro ----------
const RO = { perfis: [], perfil: null, lista: [], agora: -1, aviso: '', alterado: false };
const TIPOS = ['sem', 'fixo', 'achar', 'seguir'];
const NOME_TIPO = { sem: 'sem câmera', fixo: 'fixo', achar: 'achar', seguir: 'seguir', video: 'vídeo' };
const arquivoDe = p => (p || '').split(/[\\/]/).pop();
function renderRoteiro(m) {
  if (m) { Object.assign(RO, m); if (m.msg) { $('#roMsg').textContent = m.msg; clearTimeout(RO.tMsg); RO.tMsg = setTimeout(() => $('#roMsg').textContent = '', 8000); } }
  const perfil = RO.perfis.find(p => p.id === RO.perfil);
  $('#roPerfilNome').textContent = $('#rvPerfil').textContent = perfil?.nome || '';
  $('#roAlterado').textContent = RO.alterado ? '· alterações não salvas' : '';
  $('#roPerfis').innerHTML = RO.perfis.map(p => `<button class="mo ${p.id === RO.perfil ? 'sel' : ''}" data-perfil="${esc(p.id)}"><span>${esc(p.nome)}<small>${p.modelo ? 'modelo do Cast' : 'meu perfil'} · ${p.n} momentos</small></span></button>`).join('');
  if (!document.activeElement?.closest('#roLista')) renderRoLista();
  renderRoSeguir();
  renderRoVivo();
}
// (0.1.9) seguir o telão do MiguelAngelus
function renderRoSeguir() {
  $('#roSeguir').checked = !!RO.seguir;
  $('#roAntes').value = String(RO.antes || 2);
  $('#roSeguirTxt').textContent = RO.seguir ? (RO.seguirTexto || 'procurando o MiguelAngelus…') : '';
  const mg = RO.seguir ? RO.miguel : null;
  $('#roMapaBox').hidden = !mg?.itens?.length;
  if (mg?.itens) $('#roMapa').innerHTML = (mg.roteiro ? `<div class="dica"><b>${esc(mg.roteiro)}</b></div>` : '') + mg.itens.map((it, k) =>
    `<div class="${k === mg.vivo ? 'vivo' : ''}"><span>${esc(it.txt)}</span><span>${it.m >= 0 ? '→ ' + esc(RO.lista[it.m]?.Nome || '?') : '<i>— fica no momento anterior</i>'}</span></div>`).join('');
}
$('#roSeguir').onchange = e => enviar({ tipo: 'rotSeguir', on: e.target.checked });
$('#roAntes').onchange = e => enviar({ tipo: 'rotAntes', n: +e.target.value });
function opcoesCenas(sel) {
  return '<option value="">— escolha a cena —</option>' + E.cenas.filter(c => !c.fonte?.startsWith('video:')).map(c => `<option value="${esc(c.id)}" ${c.id === sel ? 'selected' : ''}>${esc(c.nome)}</option>`).join('');
}
function opcoesCam(sel) { return '<option value="">— a da cena —</option>' + CAM.lista.map(c => `<option value="${esc(c.Id)}" ${c.Id === sel ? 'selected' : ''}>${esc(c.Nome)}</option>`).join(''); }
function opcoesPos(camId, sel) {
  const c = CAM.lista.find(x => x.Id === camId); if (!c) return '<option value="-1">— a salva na cena —</option>';
  return '<option value="-1">— a salva na cena —</option>' + c.Posicoes.slice().sort((a, b) => a.N - b.N).map(p => `<option value="${p.N}" ${p.N === sel ? 'selected' : ''}>${esc(p.Nome)}</option>`).join('');
}
// (0.1.9) pessoa do seguir/achar: os cadastros guardados (aba Câmera que segue)
let PESSOAS = [];
function opcoesPessoa(sel, tipo) {
  const vazio = tipo === 'achar' ? '— o maior rosto —' : '— o rosto em uso —';
  const falta = sel && !PESSOAS.some(p => p.id === sel) ? `<option value="${esc(sel)}" selected>(cadastro apagado)</option>` : '';
  return `<option value="">${vazio}</option>` + falta + PESSOAS.map(p => `<option value="${esc(p.id)}" ${p.id === sel ? 'selected' : ''}>${esc(p.nome)}${p.funcao ? ' · ' + esc(p.funcao) : ''}</option>`).join('');
}
const selPessoa = (o, tipo) => tipo === 'seguir' || tipo === 'achar'
  ? `<select data-c="Pessoa" title="${tipo === 'achar' ? 'Quem procurar na posição (vazio = centraliza o maior rosto)' : 'Quem seguir (vazio = o rosto em uso na aba Câmera que segue)'}">${opcoesPessoa(o.Pessoa, tipo)}</select>` : '';
// (0.1.19) nº do momento editável: digitar a posição leva o momento para lá (os de depois descem uma posição)
const numMomento = i => `<input class="n n-ed" data-a-n type="number" min="1" max="${RO.lista.length}" value="${i + 1}" title="Posição deste momento: digite outro número e tecle Enter para levá-lo para lá (os seguintes descem uma posição)">`;
function renderRoLista() {
  $('#roLista').innerHTML = RO.lista.map((m, i) => {
    const acoes = `<span class="acoes"><button data-a="sobe" title="Subir">▲</button><button data-a="desce" title="Descer">▼</button><button data-a="tira" title="Tirar do roteiro">✕</button></span>`;
    if (m.Tipo === 'video') return `<div class="rolinha video ${i === RO.agora ? 'agora' : ''}" data-i="${i}">
      ${numMomento(i)}<input data-c="Nome" value="${esc(m.Nome)}"><span class="tp t-video" style="justify-self:start">vídeo</span>
      <span class="campos"><button class="peq" data-a="arquivo" title="${esc(m.Video)}" style="flex:1;overflow:hidden;text-overflow:ellipsis;white-space:nowrap">🎬 ${esc(arquivoDe(m.Video) || 'escolher arquivo…')}</button></span>
      <span class="campos"><button class="peq" data-a="segue" style="flex:1">${m.Segue ? 'Ao acabar: segue sozinho' : 'Ao acabar: espera'}</button></span>${acoes}</div>`;
    const comCam = m.Tipo !== 'sem';
    // (0.1.9) outras cenas/câmeras do mesmo momento (o Cast usa a de câmera livre) e o nome no MiguelAngelus
    const outras = (m.Outras || []).map((o, k) => `<div class="rolinha ro-ou" data-i="${i}" data-o="${k}">
      <span></span><span class="dica" style="text-align:right">ou, se a câmera de cima estiver no ar:</span><span></span>
      <select data-c="Cena">${opcoesCenas(o.Cena)}</select>
      <span class="campos">${comCam ? `<select data-c="Camera">${opcoesCam(o.Camera)}</select><select data-c="Posicao">${opcoesPos(o.Camera, o.Posicao)}</select>${selPessoa(o, m.Tipo)}` : ''}</span>
      <span class="acoes"><button data-a="sobeOutra" title="Passar esta câmera na frente (o Cast tenta primeiro a de cima)">▲</button><button data-a="desceOutra" title="Deixar esta câmera para depois" ${k === m.Outras.length - 1 ? 'disabled' : ''}>▼</button><button data-a="tiraOutra" title="Tirar esta opção">✕</button></span></div>`).join('');
    // (0.1.15) 🎙 gravar à parte (cortes da homilia): automático = só a Homilia
    const autoGrava = /(^|[^a-z])homilia([^a-z]|$)/.test((m.Nome || '').normalize('NFD').replace(/[̀-ͯ]/g, '').toLowerCase());
    const grava = m.GravarParte ?? autoGrava;
    const btnGrava = `<button class="peq ${grava ? 'ligado' : ''}" data-a="gravaParte" title="Grava este momento num arquivo à parte (pasta de gravações › Momentos), para fazer cortes para o Instagram. Grava mesmo sem a live nem a gravação ligadas (ex.: plano B pelo OBS). Clique para trocar: automático (só a Homilia) → sempre → nunca" ${grava ? '' : 'style="opacity:.55"'}>🎙${grava ? ' grava à parte' : m.GravarParte === false ? ' nunca grava' : ''}${m.GravarParte == null && grava ? ' (automático)' : ''}</button>`;
    const extra = `<div class="ro-extra" data-i="${i}">${comCam ? `<button class="peq" data-a="outra" title="Outra cena (outra câmera) para este momento: o Cast escolhe a que não está no ar">+ outra câmera</button>` : ''}${btnGrava}
      ${RO.seguir ? `<label class="dica">No MiguelAngelus: <input data-c="Miguel" value="${esc(m.Miguel || '')}" placeholder="automático (pelo nome)" title="Como este momento aparece no roteiro do MiguelAngelus, separado por vírgulas (ex.: Glória, Hino de louvor). Vazio = pelo nome do momento."></label>` : ''}</div>`;
    return `<div class="romomento ${i === RO.preparado ? 'prep' : ''}"><div class="rolinha ${i === RO.agora ? 'agora' : ''}" data-i="${i}">
      ${numMomento(i)}<input data-c="Nome" value="${esc(m.Nome)}">
      <button class="tpb tp t-${m.Tipo}" data-a="tipo" title="Clique para trocar o tipo">${NOME_TIPO[m.Tipo]}</button>
      <select data-c="Cena">${opcoesCenas(m.Cena)}</select>
      <span class="campos">${comCam ? `<select data-c="Camera">${opcoesCam(m.Camera)}</select><select data-c="Posicao">${opcoesPos(m.Camera, m.Posicao)}</select>${selPessoa(m, m.Tipo)}` : '<span class="dica">—</span>'}</span>${acoes}</div>${outras}${extra}</div>`;
  }).join('') || '<p class="dica">Nenhum momento. Use "+ Momento".</p>';
}
const roMexe = f => { const l = JSON.parse(JSON.stringify(RO.lista)); f(l); RO.lista = l; RO.alterado = true; renderRoLista(); $('#roAlterado').textContent = '· alterações não salvas'; enviar({ tipo: 'rotEditar', lista: l }); };
$('#roLista').addEventListener('click', e => {
  const b = e.target.closest('[data-a]'), row = e.target.closest('[data-i]'); if (!b || !row) return;
  const i = +row.dataset.i, a = b.dataset.a;
  if (a === 'tipo') roMexe(l => { l[i].Tipo = TIPOS[(TIPOS.indexOf(l[i].Tipo) + 1) % TIPOS.length]; });
  else if (a === 'sobe' && i > 0) moverMomento(i, i - 1, b);
  else if (a === 'desce' && i < RO.lista.length - 1) moverMomento(i, i + 1, b);
  else if (a === 'tira' && confirm(`Tirar "${RO.lista[i].Nome}" do roteiro?`)) roMexe(l => l.splice(i, 1));
  else if (a === 'segue') roMexe(l => { l[i].Segue = !l[i].Segue; });
  else if (a === 'gravaParte') roMexe(l => { const g = l[i].GravarParte; l[i].GravarParte = g == null ? true : g === true ? false : null; delete l[i].GravaAParte; });
  else if (a === 'arquivo') enviar({ tipo: 'rotVideo', i });
  // (0.1.9) outra câmera: sugere a próxima câmera cadastrada que ainda não está neste momento
  else if (a === 'outra') roMexe(l => {
    const usadas = [l[i].Camera, ...(l[i].Outras || []).map(o => o.Camera)];
    const cam = CAM.lista.find(c => !usadas.includes(c.Id))?.Id || '';
    (l[i].Outras ||= []).push({ Cena: '', Camera: cam, Posicao: -1 });
  });
  else if (a === 'tiraOutra') roMexe(l => l[i].Outras.splice(+row.dataset.o, 1));
  // (0.1.9) ordem das câmeras do momento: a de cima é a primeira tentada (a linha principal conta como a primeira)
  else if (a === 'sobeOutra' || a === 'desceOutra') roMexe(l => {
    const m = l[i], k = +row.dataset.o + 1, j = a === 'sobeOutra' ? k - 1 : k + 1;
    const ops = [{ Cena: m.Cena, Camera: m.Camera, Posicao: m.Posicao }, ...m.Outras];
    if (j < 0 || j >= ops.length) return;
    [ops[k], ops[j]] = [ops[j], ops[k]];
    Object.assign(m, ops[0]); m.Outras = ops.slice(1);
  });
});
// (0.1.19) Leva o momento de i para j (os do meio andam uma posição). Com as setinhas, a tela rola junto: a setinha
// do momento que andou fica embaixo do mouse, e o clique repetido continua mexendo o MESMO momento. Ele pisca dourado.
const linhaDoMomento = j => $(`#roLista .rolinha[data-i="${j}"]:not(.ro-ou)`);
function rolador(el) {
  for (let p = el?.parentElement; p; p = p.parentElement) {
    const o = getComputedStyle(p).overflowY;
    if ((o === 'auto' || o === 'scroll') && p.scrollHeight > p.clientHeight) return p;
  }
  return document.scrollingElement;
}
function moverMomento(i, j, botao) {
  j = Math.max(0, Math.min(RO.lista.length - 1, j));
  if (i === j) return renderRoLista();
  const antes = botao ? botao.getBoundingClientRect().top : null;
  roMexe(l => { const [m] = l.splice(i, 1); l.splice(j, 0, m); });
  const linha = linhaDoMomento(j);
  if (!linha) return;
  if (botao) {
    const nb = linha.querySelector(`[data-a="${botao.dataset.a}"]`);
    if (nb && antes != null) {
      rolador(linha).scrollBy(0, nb.getBoundingClientRect().top - antes);
      // no topo (ou no fim) da página não há para onde rolar: abre um espaço acima (ou abaixo) da lista, para a setinha
      // continuar embaixo do mouse; o espaço some quando o mouse sai da lista
      const falta = nb.getBoundingClientRect().top - antes;
      if (falta < -1) { const e = espacoRoteiro('roEspacoCima', 'beforebegin'); e.style.height = (e.offsetHeight - falta) + 'px'; }
      else if (falta > 1) { const e = espacoRoteiro('roEspacoBaixo', 'afterend'); e.style.height = (e.offsetHeight + falta) + 'px'; rolador(linha).scrollBy(0, falta); }
    }
  } else linha.scrollIntoView({ block: 'center' });
  linha.classList.add('mexido');
  setTimeout(() => linha.classList.remove('mexido'), 1200);
}
function espacoRoteiro(id, onde) {
  let e = document.getElementById(id);
  if (!e) { e = document.createElement('div'); e.id = id; e.className = 'ro-espaco'; e.style.height = '0px'; $('#roLista').insertAdjacentElement(onde, e); }
  return e;
}
$('#roLista').addEventListener('mouseleave', () => { for (const id of ['roEspacoCima', 'roEspacoBaixo']) document.getElementById(id)?.remove(); });
$('#roLista').addEventListener('keydown', e => { if (e.key === 'Enter' && e.target.matches('[data-a-n]')) { e.preventDefault(); e.target.blur(); } });
$('#roLista').addEventListener('change', e => {
  if (e.target.matches('[data-a-n]')) {
    const row = e.target.closest('[data-i]'), i = +row.dataset.i, n = parseInt(e.target.value, 10);
    return Number.isFinite(n) ? moverMomento(i, n - 1) : renderRoLista();
  }
  const c = e.target.dataset.c, row = e.target.closest('[data-i]'); if (!c || !row) return;
  const i = +row.dataset.i, v = e.target.value, o = row.dataset.o;
  roMexe(l => {
    const alvo = o !== undefined ? l[i].Outras[+o] : l[i];
    if (c === 'Posicao') alvo.Posicao = +v; else alvo[c] = v;
    if (c === 'Camera') alvo.Posicao = -1;
  });
});
$('#roMais').onclick = () => {
  roMexe(l => l.push({ Nome: 'Momento', Tipo: 'fixo', Cena: '', Camera: '', Posicao: -1, Video: '', Segue: true }));
  // (0.1.19) o novo entra no fim com o número já selecionado: é só digitar a posição e Enter
  const linha = linhaDoMomento(RO.lista.length - 1), n = linha?.querySelector('[data-a-n]');
  if (n) { linha.scrollIntoView({ block: 'center' }); n.focus(); n.select(); linha.classList.add('mexido'); setTimeout(() => linha.classList.remove('mexido'), 1500); }
};
$('#roVideoIni').onclick = () => enviar({ tipo: 'rotVideo', i: -1, noFim: false });
$('#roVideoFim').onclick = () => enviar({ tipo: 'rotVideo', i: -1, noFim: true });
function videoEscolhido(m) {
  const nome = arquivoDe(m.caminho).replace(/\.[^.]+$/, '');
  if (m.i >= 0) roMexe(l => { l[m.i].Video = m.caminho; if (/^(Vídeo|Momento)$/.test(l[m.i].Nome)) l[m.i].Nome = nome; });
  else roMexe(l => { const it = { Nome: nome, Tipo: 'video', Cena: '', Camera: '', Posicao: -1, Video: m.caminho, Segue: true };
    if (m.noFim) l.splice(Math.max(0, l.length - 1), 0, it); else l.splice(Math.min(1, l.length), 0, it); });
}
$('#roPerfis').addEventListener('click', e => {
  const b = e.target.closest('[data-perfil]'); if (!b || b.dataset.perfil === RO.perfil) return;
  if (RO.alterado && !confirm('Há alterações não salvas neste perfil. Trocar mesmo assim (e perder as alterações)?')) return;
  enviar({ tipo: 'rotEscolher', id: b.dataset.perfil });
});
$('#roSalvar').onclick = () => enviar({ tipo: 'rotSalvar' });
$('#roNovo').onclick = () => { const n = prompt('Nome do novo perfil (ex.: Missa das 19h com coral):'); if (n) enviar({ tipo: 'rotNovo', nome: n }); };
$('#roRenomear').onclick = () => { const p = RO.perfis.find(x => x.id === RO.perfil); const n = prompt('Novo nome do perfil:', p?.nome || ''); if (n) enviar({ tipo: 'rotRenomear', nome: n }); };
$('#roApagar').onclick = () => { const p = RO.perfis.find(x => x.id === RO.perfil); if (p && confirm(`Apagar o perfil "${p.nome}"?`)) enviar({ tipo: 'rotApagar' }); };
$('#roExportar').onclick = () => enviar({ tipo: 'rotExportar' });
$('#roImportar').onclick = () => enviar({ tipo: 'rotImportar' });
$('#roEncerrar').onclick = () => { if (confirm('Encerrar a celebração no roteiro? (a transmissão e a cena no ar não mudam)')) enviar({ tipo: 'rotEncerrar' }); };   // (0.1.47)
$('#roIniciar').onclick = () => { enviar({ tipo: 'rotIniciar' }); document.querySelector('nav [data-tela="mesa"]').click(); };

// ao vivo
function renderRoVivo() {
  const prox = RO.lista[RO.agora + 1];
  $('#rvLista').innerHTML = RO.lista.map((m, i) => {
    const cena = m.Tipo === 'video' ? arquivoDe(m.Video) : (E.cenas.find(c => c.id === m.Cena)?.nome || '— sem cena —');
    return `<button class="mo ${i < RO.agora ? 'feito' : ''} ${i === RO.agora ? 'agora' : ''} ${i === RO.preparado ? 'prep' : ''}" data-ir="${i}" ${i === RO.preparado ? 'title="Preparado no Preview: aperte Transição"' : ''}>${esc(m.Nome)} <span class="tp t-${m.Tipo}">${NOME_TIPO[m.Tipo]}</span>${i === RO.preparado ? '<span class="tp t-prep">no Preview</span>' : ''}<span class="dir">${esc(cena)}</span></button>`;
  }).join('');
  $('#rvSeguir').hidden = !RO.seguir;
  $('#rvSeguir').textContent = RO.seguir ? '🔗 ' + (RO.seguirTexto || 'procurando o MiguelAngelus…') : '';
  $('#rvProximo').textContent = prox ? 'Próximo momento: ' + prox.Nome : (RO.agora >= 0 ? 'Fim do roteiro' : 'Próximo momento');
  $('#rvProximo').disabled = !prox;
  $('#rvAviso').textContent = RO.aviso || '';
  // (0.1.13) rola só DENTRO da lista (scrollIntoView rolava a janela inteira a cada momento passado pelo Stream Dock),
  // e só se "rolar a lista" estiver ligado
  const ag = $('#rvLista .agora'), lista = $('#rvLista');
  if (ag && rvRolar() && !RO.rolou?.[RO.agora]) {
    const topo = ag.offsetTop - lista.offsetTop, fim = topo + ag.offsetHeight;
    if (topo < lista.scrollTop) lista.scrollTop = topo;
    else if (fim > lista.scrollTop + lista.clientHeight) lista.scrollTop = fim - lista.clientHeight;
  }
  renderVideoBar();
}
function rvRolar() { try { return localStorage.getItem('rvRolar') !== '0'; } catch (_) { return true; } }
$('#rvRolar').checked = rvRolar();
$('#rvRolar').onchange = e => { try { localStorage.setItem('rvRolar', e.target.checked ? '1' : '0'); } catch (_) {} };

// (0.1.14) 🔒 Travar a tela (só no Ao vivo): a janela fica parada onde está — o Stream Dock, o roteiro e as cenas que
// mudam de tamanho não a deslocam mais, e o Preview e o Programa continuam à vista. As listas de dentro ainda rolam.
const TRAVA = { on: lsCast('travarTela') === '1', y: 0 };
function aplicarTrava() {
  const ativa = TRAVA.on && !$('[data-tela="mesa"]').hidden;
  const raiz = document.documentElement;
  if (ativa && !raiz.classList.contains('tela-travada')) TRAVA.y = scrollY;
  raiz.classList.toggle('tela-travada', ativa);
  $('#btnTravar').textContent = TRAVA.on ? '🔒 Tela travada' : '🔓 Travar a tela';
  $('#btnTravar').classList.toggle('ligado', TRAVA.on);
}
$('#btnTravar').onclick = () => { TRAVA.on = !TRAVA.on; lsCast('travarTela', TRAVA.on ? '1' : '0'); aplicarTrava(); };
// travada, ninguém rola a janela (só o programa poderia): volta para onde estava
window.addEventListener('scroll', () => { if (document.documentElement.classList.contains('tela-travada') && scrollY !== TRAVA.y) scrollTo(scrollX, TRAVA.y); });
aplicarTrava();
function renderVideoBar() {
  const m = RO.lista[RO.agora];
  const vid = m?.Tipo === 'video' ? E.cenas.find(c => c.fonte === 'video:' + m.Video) : null;
  $('#rvVideo').hidden = !vid;
  if (!vid) return;
  const est = vid.estado || '', t = /(\d+:\d+(?::\d+)?)\s*\/\s*(\d+:\d+(?::\d+)?)/.exec(est);
  const seg = s => s.split(':').reduce((a, x) => a * 60 + +x, 0);
  $('#rvVidNome').textContent = '▶ ' + arquivoDe(m.Video);
  $('#rvVidTempo').textContent = t ? `${t[1]} de ${t[2]}` : est;
  $('#rvVidPct').style.width = (est === 'terminou' ? 100 : t ? Math.round(100 * seg(t[1]) / Math.max(1, seg(t[2]))) : 0) + '%';
  const prox = RO.lista[RO.agora + 1];
  $('#rvVidDepois').textContent = est === 'terminou' ? 'Acabou · parado no último quadro' : prox ? 'Depois: ' + prox.Nome + (m.Segue ? ' (entra sozinho)' : ' (espera você apertar)') : 'Último momento';
}
$('#rvLista').addEventListener('click', e => { const b = e.target.closest('[data-ir]'); if (b) enviar({ tipo: 'rotIr', i: +b.dataset.ir }); });
$('#rvProximo').onclick = () => enviar({ tipo: 'rotProximo' });
$('#rvAnterior').onclick = () => enviar({ tipo: 'rotAnterior' });
$('#rvPular').onclick = () => enviar({ tipo: 'rotProximo' });
$('#rvAbrir').onclick = () => document.querySelector('nav [data-tela="roteiro"]').click();

// ---------- capa da live ----------
const CP = { cfg: null, modo: 'capa' };
const CP_CAMPOS = { cpTitulo: 'Titulo', cpChamada: 'Chamada', cpExtra: 'Extra', cpCelebrante: 'Celebrante', cpCelebracao: 'Celebracao', cpProxima: 'Proxima' };
const CP_IMG_INFO = {
  folheto: 'A ilustração do folheto da semana costuma ter direitos autorais: serve para a capa da paróquia, fica só neste computador e nunca vai para exemplos públicos.',
  foto: 'Uma foto do altar ou da fachada, da própria paróquia. Escolhida uma vez.',
  simbolo: 'Desenho próprio do Cast (hóstia e cálice), para quando não houver ilustração.'
};
function renderCapa(m) {
  CP.cfg = m.cfg; CP.modo = m.modo || CP.modo; CP.pal = m.paletas; CP.ult = m;
  const c = m.cfg, foco = document.activeElement;
  for (const [id, k] of Object.entries(CP_CAMPOS)) if (foco !== $('#' + id)) $('#' + id).value = c[k] || '';
  if (foco !== $('#cpQuando')) $('#cpQuando').value = (c.Quando || '').slice(0, 16);
  $('#cpQuandoMi').textContent = c.SeguirMiguel ? '· pela agenda do MiguelAngelus, quando ele estiver na rede' : '';
  // (0.1.32) MAT-0054: Missa ou Evento (Auto de Natal, show, palestra…)
  // (0.1.36) mais dois tipos, que funcionam como um evento: 🎓 Treinamento e 🎙 Podcast
  const tipo = ['evento', 'treinamento', 'podcast'].includes(c.Tipo) ? c.Tipo : 'missa', ev = tipo !== 'missa', trn = tipo === 'treinamento', pod = tipo === 'podcast';
  $$('#cpTipos [data-tipo]').forEach(b => b.classList.toggle('ligado', b.dataset.tipo === tipo));
  $('#cpTipoInfo').textContent = trn ? 'Treinamento: "Treinamento ao vivo", o desenho do capelo com o livro, "Com" no lugar de "Celebrante", verde (dá para trocar a cor). O que vai ser ensinado vai em "Celebração". Depois, volte para Missa.'
    : pod ? 'Podcast: "Podcast ao vivo", o desenho do microfone, "Apresentação" no lugar de "Celebrante", roxo (dá para trocar a cor). O episódio vai em "Celebração" e o próximo, em "Próxima". Depois, volte para Missa.'
    : ev ? 'Evento: sem o nome e a cor do calendário; "Apresentação" no lugar de "Celebrante"; a agenda do MiguelAngelus não mexe na data. Depois do evento, volte para Missa.' : 'Missa: nome e cor da celebração saem do calendário.';
  $('#cpTemaRot').hidden = tipo !== 'evento';
  if (foco !== $('#cpTema')) $('#cpTema').value = c.Tema || '';
  $('#cpCelebranteRot').textContent = trn ? 'Com' : ev ? 'Apresentação' : 'Celebrante';
  $('#cpCelebrante').placeholder = trn ? 'Quem ensina (ex.: Marcio, da Pascom)' : pod ? 'Quem apresenta (ex.: Pe. … e Pascom)' : ev ? 'Grupo de teatro, catequese…' : 'Padre …';
  $('#cpCelAuto').textContent = trn ? '· o assunto (ex.: Como usar o MiguelAngelus)' : pod ? '· o episódio (ex.: Ep. 3 — O Advento em família)' : ev ? '· opcional (ex.: o nome da paróquia)' : '· do calendário: ' + m.celebracaoAuto;
  $('#cpCelebracao').placeholder = trn ? 'Como usar o MiguelAngelus' : pod ? 'Ep. 1 — …' : ev ? 'vazio = não aparece' : m.celebracaoAuto;
  // (0.1.17) modelos, fundos, letras, enfeites, cor da paróquia, marcas e estilos
  $('#cpModelos').innerHTML = (m.modelos || []).map(x => `<button data-mod="${x.id}" class="${x.id === c.Modelo ? 'ligado' : ''}">${esc(x.nome)}</button>`).join('');
  $('#cpFundos').innerHTML = (m.fundos || []).map(x => `<button data-fundo="${x.id}" class="${x.id === (c.Fundo || 'padrao') ? 'ligado' : ''}">${esc(x.nome)}</button>`).join('');
  $('#cpLetras').innerHTML = (m.letras || []).map(x => `<button data-letra="${x.id}" class="${x.id === (c.Letras || 'classica') ? 'ligado' : ''}" style="font-family:'${x.fonte}';font-style:${x.estilo}">${esc(x.nome)}</button>`).join('');
  const TEMAS = { advento: 'Advento (as velas acesas pela semana)', natal: 'Natal', quaresma: 'Quaresma', pascoa: 'Páscoa', pentecostes: 'Pentecostes', maria: 'Nossa Senhora', jose: 'São José', eucaristia: 'Eucaristia', comum: 'Tempo Comum' };
  $('#cpFundoInfo').textContent = c.Fundo === 'tema' ? (ev && c.Tema ? `Desenho escolhido: ${TEMAS[m.temaDia] || m.temaDia}.` : `Pela data da celebração: ${TEMAS[m.temaDia] || m.temaDia}.`)
    : c.Fundo === 'foto' ? (c.Imagem === 'simbolo' ? 'Escolha a ilustração ou a foto (em Imagem, abaixo): sem ela fica o fundo Luz e riscos.' : 'A imagem escolhida em Imagem, bem desfocada, com a cor por cima.')
    : c.Modelo === 'cartao' ? 'No modelo Cartão, com uma foto ou ilustração escolhida, o fundo é ela desfocada.' : '';
  if (foco !== $('#cpDivisor')) $('#cpDivisor').value = c.Divisor || 'cruz';
  if (foco !== $('#cpMoldura')) $('#cpMoldura').value = c.Moldura || 'fio';
  if (foco !== $('#cpCorPar') && /^#[0-9a-f]{6}$/i.test(c.CorParoquia || '')) $('#cpCorPar').value = c.CorParoquia;
  $('#cpDestaque').value = c.Destaque || '';
  if (foco !== $('#cpParoquia')) $('#cpParoquia').value = c.Paroquia || '';
  $('#cpParoquia').placeholder = m.paroquiaMiguel || 'Paróquia …';
  $('#cpParMi').textContent = m.paroquiaMiguel ? '· vazio = "' + m.paroquiaMiguel + '", do MiguelAngelus' : '';
  if (foco !== $('#cpPadroeiro')) $('#cpPadroeiro').value = c.Padroeiro || '';
  $('#cpMostrarPar').checked = !!c.MostrarParoquia;
  $('#cpMarcasPos').value = c.MarcasPos || 'texto';
  $('#cpMarcasTam').value = String(c.MarcasTam === 0.75 || c.MarcasTam === 1.35 ? c.MarcasTam : 1);
  $('#cpEstilos').innerHTML = (c.Estilos || []).length ? c.Estilos.map((e, i) => `<span class="cpestilo"><button class="peq" data-estilo="${i}" title="Usar este estilo">${esc(e.Nome || 'Estilo ' + (i + 1))}</button><button class="peq x" data-tirar-estilo="${i}" title="Apagar este estilo">✕</button></span>`).join('') : '<span class="dica">Nenhum guardado ainda.</span>';
  $$('#cpImagens [data-img]').forEach(b => b.classList.toggle('ligado', b.dataset.img === c.Imagem));
  $$('#cpModos [data-modo]').forEach(b => b.classList.toggle('ligado', b.dataset.modo === CP.modo));
  const nomeAuto = m.paletas[m.corAuto]?.nome || m.corAuto;
  $('#cpCorInfo').textContent = c.Cor ? `Escolhida à mão: ${m.paletas[c.Cor]?.nome}. O calendário diria ${nomeAuto}.` : `Automática: ${nomeAuto}, pelo calendário litúrgico.`;
  $('#cpCores').innerHTML = `<button data-cor="" class="${c.Cor ? '' : 'ligado'}">Automática</button>` +
    Object.entries(m.paletas).map(([k, p]) => `<button class="sw ${c.Cor === k ? 'ligado' : ''}" data-cor="${k}" title="${esc(p.nome)}" aria-label="${esc(p.nome)}" style="background:${p.amostra}"></button>`).join('') +
    `<button class="${c.Cor === 'paroquia' ? 'ligado' : ''}" data-cor="paroquia" title="O fundo na cor da paróquia, em vez da cor litúrgica">Cor da paróquia</button>`;
  if (c.Cor === 'paroquia') $('#cpCorInfo').textContent = `Cor da paróquia no fundo. O calendário diria ${nomeAuto}.`;
  const arq = c.Imagem === 'folheto' ? c.Folheto : c.Imagem === 'foto' ? c.Foto : '';
  $('#cpEscolherImg').hidden = c.Imagem === 'simbolo';
  $('#cpImgNome').textContent = c.Imagem === 'simbolo' ? '' : (arquivoDe(arq) || 'nenhum arquivo escolhido');
  $('#cpImgInfo').textContent = CP_IMG_INFO[c.Imagem] || '';
  [['marca1', 'Brasão da paróquia', c.Marca1, c.UsarMarca1], ['marca2', 'Logo da Pascom', c.Marca2, c.UsarMarca2]].forEach(([q, nome, arq, usar]) => {
    const b = $(`[data-marca="${q}"]`); b.textContent = nome; b.classList.toggle('ligado', !!arq && usar); b.disabled = !arq;
    b.nextElementSibling.textContent = arq ? arquivoDe(arq) : 'nenhum arquivo';
  });
  $('#cpCenas').textContent = m.cenas ? 'Cenas já estão no Ao vivo' : 'Criar as cenas no Ao vivo';
  $('#cpCenas').disabled = !!m.cenas;
  if (m.msg) { $('#cpMsg').textContent = m.msg; clearTimeout(CP.tMsg); CP.tMsg = setTimeout(() => $('#cpMsg').textContent = '', 10000); }
  const aj = c.Ajustes?.[c.Modelo || 'arco'];
  $('#cpAjVoltar').disabled = !aj || !Object.keys(aj).length;
  if (typeof vsMostrar === 'function') vsMostrar();   // (0.1.33) o painel da Via Sacra segue o tipo e o desenho da capa
}
function capaMudar(f) { if (!CP.cfg) return; f(CP.cfg); enviar({ tipo: 'capaMudar', cfg: CP.cfg, modo: CP.modo }); }
for (const [id, k] of Object.entries(CP_CAMPOS)) $('#' + id).addEventListener('input', e => { clearTimeout(CP.tDig); CP.tDig = setTimeout(() => capaMudar(c => c[k] = e.target.value), 350); });
$('#cpTipos').addEventListener('click', e => {
  const b = e.target.closest('[data-tipo]'); if (!b) return;
  capaMudar(c => {
    c.Tipo = b.dataset.tipo;
    const titulosPadrao = ['', 'Santa Missa', 'Treinamento', 'Podcast', 'Transmissão especial'];
    if (c.Tipo === 'evento') { if (titulosPadrao.includes(c.Titulo || '')) c.Titulo = ''; if (!c.Tema) c.Tema = 'natal'; c.Proxima = ''; c.Celebracao = ''; if (c.Fundo === 'padrao') c.Fundo = 'tema'; }
    // (0.1.36) Treinamento e Podcast: o título fica o padrão do tipo; o fundo Tema (do calendário) vira Degradê
    else if (c.Tipo === 'treinamento' || c.Tipo === 'podcast') { if (titulosPadrao.includes(c.Titulo || '')) c.Titulo = ''; c.Proxima = ''; c.Celebracao = ''; c.Cor = ''; if (c.Fundo === 'tema') c.Fundo = 'degrade'; }
    else if (!c.Titulo) c.Titulo = 'Santa Missa';
  });
});
$('#cpTema').addEventListener('change', e => capaMudar(c => c.Tema = e.target.value));
$('#cpQuando').addEventListener('change', e => { if (e.target.value) capaMudar(c => c.Quando = e.target.value + ':00'); });
$('#cpModelos').addEventListener('click', e => { const b = e.target.closest('[data-mod]'); if (b) capaMudar(c => c.Modelo = b.dataset.mod); });
$('#cpCores').addEventListener('click', e => {
  const b = e.target.closest('[data-cor]'); if (!b) return;
  capaMudar(c => { c.Cor = b.dataset.cor; if (c.Cor === 'paroquia' && !/^#[0-9a-f]{6}$/i.test(c.CorParoquia || '')) c.CorParoquia = $('#cpCorPar').value; });
});
// (0.1.17) fundo, letras, enfeites, paróquia, marcas, estilos e sugestões
$('#cpFundos').addEventListener('click', e => { const b = e.target.closest('[data-fundo]'); if (b) capaMudar(c => c.Fundo = b.dataset.fundo); });
$('#cpLetras').addEventListener('click', e => { const b = e.target.closest('[data-letra]'); if (b) capaMudar(c => c.Letras = b.dataset.letra); });
$('#cpDivisor').addEventListener('change', e => capaMudar(c => c.Divisor = e.target.value));
$('#cpMoldura').addEventListener('change', e => capaMudar(c => c.Moldura = e.target.value));
$('#cpCorPar').addEventListener('change', e => capaMudar(c => c.CorParoquia = e.target.value));
$('#cpDestaque').addEventListener('change', e => capaMudar(c => { c.Destaque = e.target.value; if (!/^#[0-9a-f]{6}$/i.test(c.CorParoquia || '')) c.CorParoquia = $('#cpCorPar').value; }));
$('#cpMostrarPar').addEventListener('change', e => capaMudar(c => c.MostrarParoquia = e.target.checked));
for (const [id, k] of [['cpParoquia', 'Paroquia'], ['cpPadroeiro', 'Padroeiro']])
  $('#' + id).addEventListener('input', e => { clearTimeout(CP.tDig); CP.tDig = setTimeout(() => capaMudar(c => c[k] = e.target.value), 350); });
$('#cpMarcasPos').addEventListener('change', e => capaMudar(c => c.MarcasPos = e.target.value));
$('#cpMarcasTam').addEventListener('change', e => capaMudar(c => c.MarcasTam = +e.target.value));
const ESTILO_CAMPOS = ['Modelo', 'Fundo', 'Letras', 'Divisor', 'Moldura', 'MarcasPos', 'MarcasTam', 'Cor', 'CorParoquia', 'Destaque', 'MostrarParoquia'];
const aplicarEstilo = (c, e) => ESTILO_CAMPOS.forEach(k => { if (e[k] !== undefined) c[k] = e[k]; });
$('#cpEstiloGuardar').onclick = () => {
  const nome = $('#cpEstiloNome').value.trim() || 'Estilo ' + ((CP.cfg?.Estilos || []).length + 1);
  capaMudar(c => { const e = { Nome: nome }; ESTILO_CAMPOS.forEach(k => e[k] = c[k]); c.Estilos = (c.Estilos || []).filter(x => x.Nome !== nome).concat([e]); });
  $('#cpEstiloNome').value = '';
};
$('#cpEstilos').addEventListener('click', e => {
  const u = e.target.closest('[data-estilo]'), t = e.target.closest('[data-tirar-estilo]');
  if (u) capaMudar(c => aplicarEstilo(c, c.Estilos[+u.dataset.estilo]));
  else if (t && confirm('Apagar o estilo "' + (CP.cfg.Estilos[+t.dataset.tirarEstilo]?.Nome || '') + '"? A capa continua como está.')) capaMudar(c => c.Estilos.splice(+t.dataset.tirarEstilo, 1));
});
CP.sugs = [];
function pedirSugestoes() { $('#cpSugs').hidden = false; $('#cpSugGrade').innerHTML = '<span class="dica">Desenhando as sugestões…</span>'; enviar({ tipo: 'capaSugestoes', semente: Math.floor(Math.random() * 1e9) }); }
$('#cpSugerir').onclick = pedirSugestoes;
$('#cpSugOutras').onclick = pedirSugestoes;
$('#cpSugFechar').onclick = () => $('#cpSugs').hidden = true;
function renderSugestoes(m) {
  CP.sugs = m.itens || [];
  const nome = (lista, id) => (lista || []).find(x => x.id === id)?.nome || id;
  $('#cpSugGrade').innerHTML = CP.sugs.map((s, i) => `<button data-sug="${i}" title="Usar esta"><img alt="" src="data:image/jpeg;base64,${s.img}"><span>${[nome(CP.ult?.modelos, s.estilo.Modelo), s.estilo.Modelo === 'faixa' ? '' : nome(CP.ult?.fundos, s.estilo.Fundo), nome(CP.ult?.letras, s.estilo.Letras)].filter(Boolean).map(esc).join(' · ')}</span></button>`).join('');
}
$('#cpSugGrade').addEventListener('click', e => { const b = e.target.closest('[data-sug]'); if (b) capaMudar(c => aplicarEstilo(c, CP.sugs[+b.dataset.sug].estilo)); });
$('#cpImagens').addEventListener('click', e => {
  const b = e.target.closest('[data-img]'); if (!b) return;
  const q = b.dataset.img, arq = q === 'folheto' ? CP.cfg?.Folheto : q === 'foto' ? CP.cfg?.Foto : 'x';
  if (!arq) enviar({ tipo: 'capaImagem', qual: q, modo: CP.modo }); else capaMudar(c => c.Imagem = q);
});
$('#cpEscolherImg').onclick = () => enviar({ tipo: 'capaImagem', qual: CP.cfg?.Imagem, modo: CP.modo });
$$('[data-escolher]').forEach(b => b.onclick = () => enviar({ tipo: 'capaImagem', qual: b.dataset.escolher, modo: CP.modo }));
$$('[data-marca]').forEach(b => b.onclick = () => capaMudar(c => { if (b.dataset.marca === 'marca1') c.UsarMarca1 = !c.UsarMarca1; else c.UsarMarca2 = !c.UsarMarca2; }));
$('#cpModos').addEventListener('click', e => { const b = e.target.closest('[data-modo]'); if (b) { CP.modo = b.dataset.modo; enviar({ tipo: 'capaPedir', modo: CP.modo }); } });
// (0.1.19, backlog 8.7) arrastar e mudar o tamanho do título, dos textos, da imagem e das marcas direto na prévia.
// Fica em Ajustes[modelo][item] = [dx, dy, escala] (dx/dy em fração da tela); a disposição escolhida é o ponto de partida.
const CP_AJ_NOMES = { titulo: 'Título', textos: 'Textos', imagem: 'Imagem', marcas: 'Brasão e logo' };
const ajModelo = () => CP.cfg?.Modelo || 'arco';
function ajDe(item) { const a = CP.cfg?.Ajustes?.[ajModelo()]?.[item]; return Array.isArray(a) && a.length >= 3 ? a.slice(0, 3).map(Number) : [0, 0, 1]; }
function renderCaixas() {
  const box = $('#cpBox'); box.querySelectorAll('.cpaj').forEach(e => e.remove());
  const cx = CP.caixas || {};
  for (const k of ['imagem', 'textos', 'titulo', 'marcas']) {   // a imagem atrás; título e marcas na frente dos textos
    const r = cx[k]; if (!r) continue;
    const d = document.createElement('div'); d.className = 'cpaj'; d.dataset.aj = k; d.title = CP_AJ_NOMES[k] + ': arraste para mover; o quadradinho muda o tamanho';
    Object.assign(d.style, { left: r[0] * 100 + '%', top: r[1] * 100 + '%', width: r[2] * 100 + '%', height: r[3] * 100 + '%' });
    d.innerHTML = `<span>${CP_AJ_NOMES[k]}</span><i></i>`; box.appendChild(d);
  }
  const aj = CP.cfg?.Ajustes?.[ajModelo()];
  $('#cpAjVoltar').disabled = !aj || !Object.keys(aj).length;
  box.classList.toggle('semaj', !$('#cpAjVer').checked);
}
$('#cpAjVer').onchange = renderCaixas;
$('#cpAjVoltar').onclick = () => capaMudar(c => { if (c.Ajustes) delete c.Ajustes[c.Modelo || 'arco']; });
$('#cpBox').addEventListener('pointerdown', e => {
  const d = e.target.closest('.cpaj'); if (!d || !CP.cfg || !CP.caixas?.[d.dataset.aj]) return;
  e.preventDefault();
  const k = d.dataset.aj, tam = e.target.tagName === 'I', B = $('#cpBox').getBoundingClientRect();
  const r0 = CP.caixas[k].slice(), a0 = ajDe(k);
  // o título e as marcas junto do texto ficam dentro do bloco de textos: o deslocamento deles vai na escala do bloco
  const dentro = k === 'titulo' || (k === 'marcas' && (CP.cfg.MarcasPos || 'texto') === 'texto');
  const sb = dentro ? ajDe('textos')[2] || 1 : 1;
  const lim = (v, a, b) => Math.max(a, Math.min(b, v));
  let a = a0.slice();
  d.setPointerCapture(e.pointerId); d.classList.add('ativo');
  const mover = ev => {
    const fx = (ev.clientX - e.clientX) / B.width, fy = (ev.clientY - e.clientY) / B.height;
    if (tam) {
      const f = lim((r0[2] + fx) / r0[2], .3 / a0[2], 3 / a0[2]);
      a = [a0[0], a0[1], +(a0[2] * f).toFixed(3)];
      d.style.width = r0[2] * f * 100 + '%'; d.style.height = r0[3] * f * 100 + '%';
    } else {
      a = [+lim(a0[0] + fx / sb, -1, 1).toFixed(4), +lim(a0[1] + fy / sb, -1, 1).toFixed(4), a0[2]];
      d.style.left = (r0[0] + fx) * 100 + '%'; d.style.top = (r0[1] + fy) * 100 + '%';
    }
  };
  const soltar = () => {
    d.removeEventListener('pointermove', mover); d.removeEventListener('pointerup', soltar); d.removeEventListener('pointercancel', soltar);
    d.classList.remove('ativo');
    if (a.join() === a0.join()) return;
    capaMudar(c => { const m = c.Modelo || 'arco'; c.Ajustes = c.Ajustes || {}; c.Ajustes[m] = c.Ajustes[m] || {}; c.Ajustes[m][k] = a; });
  };
  d.addEventListener('pointermove', mover); d.addEventListener('pointerup', soltar); d.addEventListener('pointercancel', soltar);
});
$('#cpExportar').onclick = () => enviar({ tipo: 'capaExportar', modo: CP.modo });
$('#cpCenas').onclick = () => enviar({ tipo: 'capaCenas', modo: CP.modo });

// ---------- início ----------
const IN = {};
function pedirInicio() { enviar({ tipo: 'inicioPedir' }); enviar({ tipo: 'capaMini' }); enviar({ tipo: 'miguelPedir' }); enviar({ tipo: 'ytPedir' }); }

// ---------- YouTube (0.0.8) ----------
const YT = {};
const PRIV = { public: 'pública', unlisted: 'não listada', private: 'privada' };
function renderYt(m) {
  Object.assign(YT, m);
  $('#ytCanal').textContent = m.conectado ? '● ' + m.canal : m.temCliente ? 'não conectado' : 'falta o ID do cliente';
  $('#ytCanal').style.color = m.conectado ? 'var(--ok)' : '';
  $('#ytConectar').textContent = m.conectado ? 'Conectar de novo' : 'Conectar';
  $('#ytConectar').disabled = !m.temCliente || m.ocupado;
  $('#ytDesconectar').hidden = !m.conectado;
  if (m.msg) { $('#ytMsg').textContent = m.msg; clearTimeout(YT.tMsg); YT.tMsg = setTimeout(() => $('#ytMsg').textContent = '', 15000); }
  // Início
  const r = $('#inYtR'), dh = m.daHora;
  if (!m.conectado) r.innerHTML = '<span class="dica">conecte a conta em Ajustes › Transmissão</span>';
  else if (m.ocupado) r.innerHTML = `<span class="dica">${esc(m.msg || 'consultando o YouTube…')}</span>`;
  else if (dh && !dh.doCast) r.innerHTML = `<span class="dica" title="${esc(dh.titulo)}">há uma live nessa hora criada fora do Cast (OBS/Studio), com outra chave</span> <button class="peq" data-yt="link">Abrir</button> <button class="peq prim" data-yt="novo">Agendar pelo Cast</button>`;
  else if (dh) r.innerHTML = `<span title="${esc(dh.titulo)}">✓ ${dh.estado === 'live' ? '<b style="color:var(--vivo,#e33)">no ar</b>' : dh.estado === 'testing' ? '<b style="color:var(--ok)">em teste</b>' : 'agendada'} · ${esc(PRIV[dh.privacidade] || dh.privacidade)}</span>
      <button class="peq" data-yt="link" title="${esc(dh.link)}">Abrir</button><button class="peq" data-yt="copiar">Copiar link</button><button class="peq" data-yt="capa" title="Envia a capa atual como miniatura desta live">Trocar a miniatura</button>`;
  else r.innerHTML = `<span class="dica">nenhuma live para ${esc(m.quandoTxt)}</span> <button class="peq prim" data-yt="novo">Agendar no YouTube</button>`;
  if (m.msg && !m.ocupado && /^YouTube:/.test(m.msg)) r.insertAdjacentHTML('beforeend', `<div class="erro" style="width:100%">${esc(m.msg)}</div>`);
  if (m.msg && !m.ocupado && dh && /^Live criada|^A live foi criada|^Miniatura/.test(m.msg)) r.insertAdjacentHTML('beforeend', `<div class="dica" style="width:100%">${esc(m.msg)}</div>`);
  if (dh?.doCast) $('#inYtCriar').hidden = true;
  renderYtVivo();
}
// (0.1.0) faixa do Ao vivo: sinal em teste → Entrar ao vivo
function renderYtVivo() {
  const dh = YT.daHora, f = YT.fase || '', est = dh?.estado || '';
  const planoB = !!YT.planoB && dh && YT.planoB === dh.id;
  const mostrar = YT.conectado && dh && dh.doCast && (YT.aoVivoCast || f || est === 'live' || est === 'testing' || planoB);
  $('#ytVivo').hidden = !mostrar; if (!mostrar) return;
  const noAr = est === 'live' || est === 'liveStarting' || f === 'no ar';
  const teste = !noAr && (est === 'testing' || f === 'em teste');
  // (0.1.23) ⏸ Plano B: só com a live no ar e o Cast mandando; depois, a chave e o ⏹ Encerrar
  $('#ytPlanoB').hidden = !(noAr && YT.aoVivoCast && !planoB);
  $('#ytVerChave').hidden = !planoB;
  $('#ytEncerrar').hidden = !(planoB || (noAr && !YT.aoVivoCast));
  if (!planoB) $('#ytChaveBox').hidden = true;
  $('#ytVivoDot').style.background = noAr ? 'var(--vivo)' : teste ? 'var(--ok)' : 'var(--av, #e0a800)';
  $('#ytVivoTxt').innerHTML = planoB && !YT.aoVivoCast ? '<b>YouTube: AO VIVO pelo plano B</b> · o Cast não está mandando; a live espera o OBS (mesma chave). Iniciar a transmissão no Cast volta para ele.'
    : noAr ? '<b>YouTube: AO VIVO</b> · ' + esc(PRIV[dh.privacidade] || '') + ' · termina quando você encerrar a transmissão'
    : teste ? '<b>YouTube: em teste</b> · o sinal está chegando; só vocês veem a prévia no Studio. Ninguém de fora vê ainda.'
    : !YT.aoVivoCast ? 'YouTube: live agendada, esperando você iniciar a transmissão'
    : 'YouTube: ' + esc(f || 'preparando…');
  $('#ytVivoBtn').hidden = noAr;
  $('#ytVivoBtn').disabled = !YT.aoVivoCast || !!f && !teste;
}
$('#ytVivoStudio').onclick = () => YT.daHora && enviar({ tipo: 'ytAbrir', url: YT.daHora.studio });
// (0.1.23) ⏸ Plano B / 🔑 chave / ⏹ Encerrar
$('#ytPlanoB').onclick = () => {
  const dh = YT.daHora; if (!dh) return;
  if (confirm('PLANO B: o Cast para de mandar, mas a live CONTINUA no ar no YouTube.\n\nDepois, no OBS, use o servidor e a chave que vão aparecer aqui e clique em Iniciar transmissão: ele entra na mesma live.\n\nNo fim, encerre a live pelo botão ⏹ Encerrar a live (ou no Studio).')) enviar({ tipo: 'ytPlanoB', id: dh.id });
};
$('#ytVerChave').onclick = () => enviar({ tipo: 'ytChave' });
$('#ytEncerrar').onclick = () => {
  const dh = YT.daHora; if (!dh) return;
  if (confirm('ENCERRAR a live no YouTube agora?\n\nQuem assiste vê que acabou. Se o OBS ainda estiver mandando, pare ele também.')) enviar({ tipo: 'ytEncerrar', id: dh.id });
};
function renderYtChave(m) {
  $('#ytChaveSrv').value = m.servidor || ''; $('#ytChaveK').value = m.chave || ''; $('#ytChaveK').type = 'password';
  $('#ytChaveBox').hidden = false;
}
$('#ytChaveVer').onclick = () => { const k = $('#ytChaveK'); k.type = k.type === 'password' ? 'text' : 'password'; };
$('#ytChaveBox').addEventListener('click', e => {
  const b = e.target.closest('[data-copiar]'); if (!b) return;
  navigator.clipboard.writeText($('#' + b.dataset.copiar).value).then(() => { const t = b.textContent; b.textContent = 'Copiado ✓'; setTimeout(() => b.textContent = t, 2000); });
});
$('#ytVivoBtn').onclick = () => {
  const dh = YT.daHora; if (!dh) return;
  if (confirm(`ENTRAR AO VIVO no YouTube agora?\n\n"${dh.titulo}" (${PRIV[dh.privacidade] || dh.privacidade})\n\nQuem tem o link (ou o canal, se for pública) passa a ver.`)) enviar({ tipo: 'ytAoVivo', id: dh.id });
};
$('#ytCliente').onclick = () => enviar({ tipo: 'ytCliente' });
$('#ytConectar').onclick = () => enviar({ tipo: 'ytConectar' });
$('#ytDesconectar').onclick = () => { if (confirm('Desconectar o Cast da conta do YouTube? As lives já criadas continuam lá.')) enviar({ tipo: 'ytDesconectar' }); };
$('#inYtR').addEventListener('click', e => {
  const b = e.target.closest('[data-yt]'); if (!b) return; const dh = YT.daHora;
  if (b.dataset.yt === 'novo') {
    $('#ytTitulo').value = YT.tituloPadrao; $('#ytDescricao').value = YT.descricao || ''; $('#ytDescricao').placeholder = YT.descricaoPadrao;
    $('#ytTags').value = ''; ytImportou = false; $('#ytImportarMsg').textContent = ''; $('#ytImportar').disabled = false;
    $('#ytPrivacidade').value = YT.privacidade || 'public';
    // (0.1.29) categoria da live
    const sc = $('#ytCategoria'); if (sc && YT.categorias && !sc.options.length) sc.innerHTML = '<option value="">a padrão do canal</option>' + YT.categorias.map(k => `<option value="${k.id}">${esc(k.nome)}</option>`).join('');
    if (sc) sc.value = YT.categoria ?? '29';
    $('#ytQuando').textContent = 'Começa ' + YT.quandoTxt + ' · capa como miniatura';
    $('#inYtCriar').hidden = false; $('#ytTitulo').focus();
  }
  else if (b.dataset.yt === 'link' && dh) enviar({ tipo: 'ytAbrir', url: dh.link });
  else if (b.dataset.yt === 'copiar' && dh) navigator.clipboard.writeText(dh.link).then(() => { b.textContent = 'Copiado ✓'; setTimeout(() => b.textContent = 'Copiar link', 2000); });
  else if (b.dataset.yt === 'capa' && dh) { if (confirm('Trocar a miniatura desta live pela capa atual?')) enviar({ tipo: 'ytMiniatura', id: dh.id }); }
});
$('#ytCancelar').onclick = () => $('#inYtCriar').hidden = true;
// (0.1.39) 📥 título, descrição e tags que o Clara Mídias deixou na nuvem para esta celebração
$('#ytImportar').onclick = () => { $('#ytImportar').disabled = true; $('#ytImportarMsg').textContent = 'Buscando na nuvem…'; enviar({ tipo: 'ytImportarMidias' }); };
let ytImportou = false;
function ytImportado(m) {
  $('#ytImportar').disabled = false;
  if (m.erro) { $('#ytImportarMsg').textContent = '⚠ ' + m.erro; return; }
  if (m.titulo) $('#ytTitulo').value = m.titulo.slice(0, 100);
  $('#ytDescricao').value = m.descricao || '';
  $('#ytTags').value = m.tags || ''; ytImportou = true;
  $('#ytImportarMsg').textContent = '✔ ' + (m.msg || 'Importado.');
}
$('#ytPrivacidade').onchange = () => enviar({ tipo: 'ytCfg', privacidade: $('#ytPrivacidade').value });
$('#ytCategoria').onchange = () => enviar({ tipo: 'ytCfg', categoria: $('#ytCategoria').value });
$('#ytDescricao').addEventListener('change', () => { if (!ytImportou) enviar({ tipo: 'ytCfg', descricao: $('#ytDescricao').value }); });
$('#ytCriarOk').onclick = () => {
  const t = $('#ytTitulo').value.trim(); if (!t) return $('#ytTitulo').focus();
  const pv = PRIV[$('#ytPrivacidade').value];
  if (!confirm(`Criar no YouTube uma live ${pv}:\n\n"${t}"\n${YT.quandoTxt}\n\nA capa vai como miniatura e o destino YouTube do Cast passa a usar a chave desta live.`)) return;
  // (0.1.39) o texto importado do Clara Mídias vale só para esta live (não fica guardado para as próximas)
  if (ytImportou) enviar({ tipo: 'ytCfg', privacidade: $('#ytPrivacidade').value });
  else enviar({ tipo: 'ytCfg', privacidade: $('#ytPrivacidade').value, descricao: $('#ytDescricao').value });
  enviar({ tipo: 'ytCriar', titulo: t, tags: $('#ytTags').value, ...(ytImportou ? { descricao: $('#ytDescricao').value } : {}) });
  $('#inYtCriar').hidden = true;
};
function renderInicio(m) {
  Object.assign(IN, m);
  $('#inTitulo').textContent = m.titulo || 'Santa Missa';
  $('#inCorDot').style.background = m.amostra;
  $('#inCelebracao').textContent = m.celebracao;
  $('#inQuando').textContent = '· ' + m.dataLonga + ', ' + m.hora;
  $('#inCelebrante').textContent = m.celebrante ? 'Celebrante: ' + m.celebrante : 'Sem celebrante definido';
  $('#inEsperaInfo').textContent = m.esperaAuto ? 'tela de espera às ' + m.horaEspera : 'tela de espera: você põe no ar';
  $('#inDestinos').innerHTML = m.destinos.map(d => `<button class="peq ${d.ligado ? 'ligado' : ''}" data-dest="${esc(d.id)}" title="${d.chave ? 'chave guardada' : 'falta a chave'}">${esc(d.nome)}</button>`).join('') || '<span class="dica">nenhuma em Ajustes › Transmissão</span>';
  const d = new Date(m.quando);
  $('#inTituloLive').textContent = `${m.titulo} · ${m.celebracao} · ${String(d.getDate()).padStart(2, '0')}/${String(d.getMonth() + 1).padStart(2, '0')} ${m.hora}`;
  if (document.activeElement !== $('#inEsperaMin')) $('#inEsperaMin').value = m.esperaMin;
  $('#inEspera').textContent = m.esperaAuto ? 'Ligada' : 'Desligada';
  $('#inEspera').classList.toggle('ligado', m.esperaAuto);
  $('#inGrav').textContent = m.gravando ? 'gravando agora' : 'use GRAVAR no Ao vivo';
  $('#inPerfil').innerHTML = RO.perfis.map(p => `<option value="${esc(p.id)}" ${p.id === RO.perfil ? 'selected' : ''}>${esc(p.nome)}</option>`).join('');
  $('#inPreparar').textContent = m.iniciado ? 'Celebração em andamento' : 'Preparar a celebração';
  $('#inIrMesa').hidden = !m.iniciado;
  if (m.msg) $('#inMsg').textContent = m.msg;
  contarInicio();
}
function renderInicioCk(m) {
  const cor = { ok: 'var(--ok)', aviso: 'var(--av)', erro: 'var(--vivo)' };
  $('#inCk').innerHTML = m.itens.map(i => `<div class="ck"><span class="dot" style="background:${cor[i.estado]}"></span>${esc(i.nome)}<span class="r">${esc(i.det)}</span></div>`).join('');
  const n = e => m.itens.filter(i => i.estado === e).length;
  $('#inResumo').innerHTML = `<span style="color:var(--ok)">${n('ok')} ok</span>` + (n('aviso') ? ` · <span style="color:var(--av)">${n('aviso')} aviso${n('aviso') > 1 ? 's' : ''}</span>` : '') + (n('erro') ? ` · <span style="color:var(--vivo)">${n('erro')} com problema</span>` : '');
}
function contarInicio() {
  if (!IN.quando) return;
  const s = Math.round((new Date(IN.quando) - Date.now()) / 1000);
  let t;
  if (s <= 0) t = s > -3 * 3600 ? 'agora' : '—';
  else if (s >= 86400) { const dd = Math.floor(s / 86400); t = dd + (dd > 1 ? ' dias' : ' dia'); }
  else { const h = Math.floor(s / 3600), mi = Math.floor(s % 3600 / 60), se = s % 60; t = (h ? h + ':' + String(mi).padStart(2, '0') : mi) + ':' + String(se).padStart(2, '0'); }
  $('#inContagem').textContent = t;
}
setInterval(() => { if (!$('section[data-tela="inicio"]').hidden) contarInicio(); }, 1000);
setInterval(() => { if (!$('section[data-tela="inicio"]').hidden) enviar({ tipo: 'inicioPedir' }); }, 20000);
$('#inDestinos').addEventListener('click', e => { const b = e.target.closest('[data-dest]'); if (!b) return; const d = IN.destinos.find(x => x.id === b.dataset.dest); enviar({ tipo: 'salvarDestino', id: d.id, ligado: !d.ligado }); setTimeout(() => enviar({ tipo: 'inicioPedir' }), 300); });
$('#inPerfil').onchange = e => { enviar({ tipo: 'rotEscolher', id: e.target.value }); setTimeout(() => enviar({ tipo: 'inicioPedir' }), 300); };
$('#inEspera').onclick = () => enviar({ tipo: 'inicioEspera', ligado: !IN.esperaAuto, min: +$('#inEsperaMin').value || 15 });
$('#inEsperaMin').onchange = () => enviar({ tipo: 'inicioEspera', ligado: !!IN.esperaAuto, min: +$('#inEsperaMin').value || 15 });
$('#inConferir').onclick = () => { $('#inCk').innerHTML = '<p class="dica">Conferindo…</p>'; enviar({ tipo: 'inicioPedir' }); };
const irCapa = () => { document.querySelector('nav [data-tela="ajustes"]').click(); abrirSecao('capa'); };
$('#inIrCapa').onclick = irCapa; $('#inEditarCapa').onclick = irCapa;
$('#inPreparar').onclick = () => { if (IN.iniciado) { document.querySelector('nav [data-tela="mesa"]').click(); return; } enviar({ tipo: 'inicioPreparar' }); };
$('#inIrMesa').onclick = () => document.querySelector('nav [data-tela="mesa"]').click();
// ---------- aparência ----------
// (0.1.21) zoom do programa inteiro pelo WebView2 (ZoomFactor), de 50 % a 200 %: Ctrl + rodinha, Ctrl +/−/0 e os botões em Aparência.
// Antes era o zoom do CSS (0,9 / 1 / 1,15), que desalinhava o mouse nas setas e nos arrastos; o valor antigo vira o passo mais perto.
const PASSOS_ZOOM = [0.5, 0.6, 0.67, 0.75, 0.8, 0.9, 1, 1.1, 1.25, 1.5, 1.75, 2];
const AP = { grandes: false, zoom: 1 };
try { AP.grandes = localStorage.getItem('cast.grandes') === '1'; AP.zoom = +(localStorage.getItem('cast.zoom') || 1); } catch {}
const passoMaisPerto = z => PASSOS_ZOOM.reduce((a, b) => Math.abs(b - z) < Math.abs(a - z) ? b : a, 1);
AP.zoom = passoMaisPerto(isFinite(AP.zoom) && AP.zoom > 0 ? AP.zoom : 1);
function aplicarAparencia() {
  $('#app').classList.toggle('grandes', AP.grandes);
  document.body.style.zoom = '';
  enviar({ tipo: 'zoom', fator: AP.zoom });
  const v = $('#apZoomValor'); if (v) v.textContent = Math.round(AP.zoom * 100) + '%';
  try { localStorage.setItem('cast.grandes', AP.grandes ? '1' : '0'); localStorage.setItem('cast.zoom', AP.zoom); } catch {}
}
function mudarZoom(passo) {
  const i = PASSOS_ZOOM.indexOf(AP.zoom);
  AP.zoom = passo === 0 ? 1 : PASSOS_ZOOM[Math.max(0, Math.min(PASSOS_ZOOM.length - 1, (i < 0 ? 6 : i) + passo))];
  aplicarAparencia(); renderAparencia();
}
function renderAparencia() {
  $$('[data-tema]').forEach(b => b.classList.toggle('ligado', b.dataset.tema === tema));
  $('#apGrandes').textContent = AP.grandes ? 'Ligado' : 'Desligado'; $('#apGrandes').classList.toggle('ligado', AP.grandes);
}
aplicarAparencia();
$$('[data-tema]').forEach(b => b.onclick = () => { tema = b.dataset.tema; aplicarTema(tema); renderAparencia(); });
$('#apGrandes').onclick = () => { AP.grandes = !AP.grandes; aplicarAparencia(); renderAparencia(); };
$$('[data-zoompasso]').forEach(b => b.onclick = () => mudarZoom(+b.dataset.zoompasso));
document.addEventListener('wheel', e => { if (!e.ctrlKey) return; e.preventDefault(); mudarZoom(e.deltaY < 0 ? 1 : -1); }, { passive: false });
document.addEventListener('keydown', e => {
  if (!e.ctrlKey || e.altKey || e.metaKey) return;
  if (e.key === '+' || e.key === '=') { e.preventDefault(); mudarZoom(1); }
  else if (e.key === '-' || e.key === '_') { e.preventDefault(); mudarZoom(-1); }
  else if (e.key === '0') { e.preventDefault(); mudarZoom(0); }
}, true);

// ---------- rede e MiguelAngelus ----------
function renderRede(m) {
  $('#redePlacas').innerHTML = m.placas.map(p => `<div class="ck">${esc(p.tipo)} · ${esc(p.nome)}<span class="r"><span class="dica">${esc(p.desc)}</span> ${esc(p.ips)}${p.mbps ? ' · ' + p.mbps + ' Mb/s' : ''}</span></div>`).join('') || '<p class="dica">Nenhuma placa de rede ligada.</p>';
  $('#redeEquip').innerHTML = m.equip.map(e => {
    const ok = e.ms >= 0 || e.ms === -2, cor = !e.mesma ? 'var(--vivo)' : ok ? 'var(--ok)' : 'var(--av)';
    const det = !e.mesma ? 'fora da rede deste computador (confira o IP)' : e.ms === -2 ? 'mesma rede · controle por UDP' : e.ms >= 0 ? `responde em ${e.ms} ms` : 'mesma rede, mas não respondeu';
    return `<div class="ck"><span class="dot" style="background:${cor}"></span>${esc(e.nome)}<span class="r">${esc(e.ip)} · ${det}</span></div>`;
  }).join('') || '<p class="dica">Nenhuma câmera com IP nem mesa de som configuradas.</p>';
  $('#redeNdi').textContent = m.ndi.length ? m.ndi.join(' · ') : 'Nenhuma imagem NDI encontrada agora.';
  if (m.net) $('#redeNet').innerHTML = m.net.map(s => `<div class="ck"><span class="dot" style="background:${s.ms >= 0 ? 'var(--ok)' : 'var(--vivo)'}"></span>${esc(s.nome)}<span class="r">${s.ms >= 0 ? 'alcança · ' + s.ms + ' ms' : 'não alcançou'}</span></div>`).join('');
  const mi = m.ndi.filter(n => /miguelangelus/i.test(n) && !/cast/i.test(n));
  $('#miStatus').innerHTML = mi.length
    ? mi.map(n => `<div class="ck"><span class="dot" style="background:var(--ok)"></span>${esc(n.replace(/\s*\(.*\)$/, ''))}<span class="r">${esc((/\((.*)\)/.exec(n) || [])[1] || '')} · imagem NDI disponível</span></div>`).join('')
    : '<p class="dica">Nenhum MiguelAngelus mandando imagem NDI na rede agora. Abra o MiguelAngelus com a faixa de letras (NDI) ligada.</p>';
}
// (0.0.5) agenda do MiguelAngelus
const MI = {};
function renderMiguel(m) {
  Object.assign(MI, m);
  $('#miAgStatus').innerHTML = m.erro ? esc(m.erro)
    : `<span style="color:var(--ok)">●</span> ${esc(m.paroquia || 'MiguelAngelus')} · ${m.origem === '127.0.0.1' ? 'neste computador' : esc(m.origem)} · ${m.total} celebração(ões) nas próximas 2 semanas · lido às ${esc(m.lido)}`;
  $('#miSeguir').textContent = m.seguir ? 'Ligado' : 'Desligado'; $('#miSeguir').classList.toggle('ligado', m.seguir);
  $('#miSoMissas').textContent = m.soMissas ? 'Ligado' : 'Desligado'; $('#miSoMissas').classList.toggle('ligado', m.soMissas);
  $('#miFolheto').textContent = m.folheto ? 'Ligado' : 'Desligado'; $('#miFolheto').classList.toggle('ligado', m.folheto);
  $('#miMarcas').textContent = m.marcas ? 'Ligado' : 'Desligado'; $('#miMarcas').classList.toggle('ligado', m.marcas);
  if (document.activeElement !== $('#miLocal'))
    $('#miLocal').innerHTML = '<option value="">Todas</option>' + m.locais.filter(l => l.sigla || l.nome)
      .map(l => `<option value="${esc(l.sigla || l.nome)}" ${(l.sigla || l.nome) === m.local ? 'selected' : ''}>${esc(l.sigla ? `${l.sigla} · ${l.nome}` : l.nome)}</option>`).join('');
  // (0.1.12) cada celebração com a caixa "transmitir"; a escolhida (a da capa) em negrito
  const algumaMarcada = (m.proximas || []).some(x => x.preparada);
  const linha = x => `<div class="ck"><label style="display:flex;gap:6px;align-items:center;cursor:pointer"><input type="checkbox" data-prep="${esc(x.chave)}" ${x.preparada ? 'checked' : ''} title="Transmitir esta celebração">`
    + `${x.escolhida ? '<b>' : ''}${esc(x.quandoTxt)}${x.escolhida ? '</b> <span class="dica">· vai ao ar (na capa)</span>' : ''}</label>`
    + `<span class="r">${esc(x.nome || '')}${x.roteiro ? ' · roteiro pronto' : ''}</span></div>`;
  $('#miProximas').innerHTML = m.erro ? '' : m.proximas.length ? m.proximas.map(linha).join('')
    : '<p class="dica" style="margin:0">Nenhuma celebração com esses filtros nas próximas 2 semanas.</p>';
  const lista = !m.erro && m.seguir ? m.proximas.slice(0, 8) : [];
  $('#inProximas').innerHTML = lista.map(linha).join('');
  $('#inProximasSem').hidden = lista.length > 0;
  $('#inProximasDica').hidden = lista.length === 0;
  // Início › Transmitir: as marcadas (ou todas, se nenhuma marcada)
  const opc = lista.filter(x => !algumaMarcada || x.preparada);
  $('#inEscolhaLinha').hidden = opc.length < 2;
  if (document.activeElement !== $('#inEscolha'))
    $('#inEscolha').innerHTML = opc.map(x => `<option value="${esc(x.chave)}" ${x.escolhida ? 'selected' : ''}>${esc(x.quandoTxt)}${x.nome ? ' · ' + esc(x.nome) : ''}</option>`).join('');
}
document.addEventListener('change', e => {
  const c = e.target.closest('[data-prep]'); if (c) enviar({ tipo: 'miguelPreparar', chave: c.dataset.prep, sim: c.checked });
});
$('#inEscolha').onchange = e => enviar({ tipo: 'miguelEscolher', chave: e.target.value });
const miCfg = mudar => enviar({ tipo: 'miguelCfg', ...mudar });     // só o que mudou
$('#miSeguir').onclick = () => miCfg({ seguir: !MI.seguir });
$('#miSoMissas').onclick = () => miCfg({ soMissas: !MI.soMissas });
$('#miFolheto').onclick = () => miCfg({ folheto: !MI.folheto });
$('#miMarcas').onclick = () => miCfg({ marcas: !MI.marcas });
$('#miLocal').onchange = e => miCfg({ local: e.target.value });
$('#miAgAtualizar').onclick = () => { $('#miAgStatus').textContent = 'Buscando…'; enviar({ tipo: 'miguelPedir' }); };
$('#redeAtualizar').onclick = () => enviar({ tipo: 'redePedir' });
$('#miAtualizar').onclick = () => enviar({ tipo: 'redePedir' });
$('#redeInternet').onclick = () => { $('#redeNet').innerHTML = '<p class="dica">Testando…</p>'; enviar({ tipo: 'redePedir', internet: true }); };

// ---------- backup e sobre ----------
$('#bkExportar').onclick = () => enviar({ tipo: 'backupExportar' });
$('#bkImportar').onclick = () => enviar({ tipo: 'backupImportar' });
$$('[data-pasta]').forEach(b => b.onclick = () => enviar({ tipo: 'abrirPastaDados', qual: b.dataset.pasta }));
// ---------- (0.1.11) atualização automática ----------
let ATU = null;
function mostrarAtualizacao(m) {
  ATU = m;
  const nova = !!m.nova;
  $('#novaVersao').hidden = !nova;
  if (nova) $('#novaVersao').textContent = '⬆ Versão ' + m.nova;
  $('#atuInstalar').hidden = !nova; $('#atuInstalar').disabled = false;
  $('#atuNotas').hidden = !(nova && m.notas);
  $('#atuNotas').textContent = nova ? (m.notas || '') : '';
  $('#atuMsg').style.color = '';
  $('#atuMsg').textContent = !m.ok ? (m.erro || 'Não consegui ver se há versão nova.')
    : !m.ligada ? 'Esta cópia do Cast não é a assinada (teste): não procura atualização.'
    : nova ? `Versão ${m.nova} disponível (você tem a ${m.atual}; ${Math.round((m.tamanho || 0) / 1048576)} MB).`
    : `Você já tem a versão mais nova (${m.atual}).`;
}
$('#atuVerificar').onclick = () => { $('#atuMsg').textContent = 'Procurando…'; enviar({ tipo: 'atualizacaoVerificar' }); };
$('#atuInstalar').onclick = () => { if (!ATU || !ATU.url) return; $('#atuInstalar').disabled = true; enviar({ tipo: 'atualizacaoInstalar', url: ATU.url }); };
// (0.1.12) nuvem
const NUV = {};
function mostrarNuvem(m) {
  Object.assign(NUV, m);
  $('#nuvLigar').textContent = m.ligada ? 'Ligado' : 'Desligado'; $('#nuvLigar').classList.toggle('ligado', m.ligada);
  $('#nuvLigar').disabled = !m.conectado;
  $('#nuvConta').textContent = m.conectado ? (m.email || 'conectada') : 'não conectada';
  $('#nuvUltima').textContent = (m.ultima || '—') + (m.resumo ? ' · ' + m.resumo : '');
  $('#nuvMiguel').hidden = m.conectado || !m.miguel;
  $('#nuvCliente').hidden = m.conectado;
  $('#nuvConectar').hidden = m.conectado || !m.temCliente;
  $('#nuvAgora').hidden = !m.ligada; $('#nuvAgora').disabled = !!m.ocupada;
  $('#nuvDesconectar').hidden = !m.conectado;
  $('#nuvReiniciar').hidden = !m.reiniciar;
  $('#nuvTopo').hidden = !m.ligada;
}
$('#nuvLigar').onclick = () => enviar({ tipo: 'nuvemLigar', sim: !NUV.ligada });
$('#nuvMiguel').onclick = () => enviar({ tipo: 'nuvemUsarMiguel' });
$('#nuvCliente').onclick = () => enviar({ tipo: 'nuvemCliente' });
$('#nuvConectar').onclick = () => enviar({ tipo: 'nuvemConectar' });
$('#nuvAgora').onclick = $('#nuvTopo').onclick = () => enviar({ tipo: 'nuvemAgora' });
$('#nuvReiniciar').onclick = () => enviar({ tipo: 'nuvemReiniciar' });
$('#nuvDesconectar').onclick = () => { if (confirm('Desconectar o Cast do Google Drive? Os ajustes ficam aqui e na nuvem.')) enviar({ tipo: 'nuvemDesconectar' }); };
enviar({ tipo: 'nuvemPedir' });
$('#novaVersao').onclick = () => { document.querySelector('nav [data-tela="ajustes"]').click(); abrirSecao('backup'); };
// ---------- cadastros de rosto guardados ----------
function renderPessoas(m) {
  $('#rtPessoasLista').innerHTML = m.lista.length ? m.lista.map(p => `<div class="ck">${esc(p.nome)}${p.funcao ? ` <span class="dica">· ${esc(p.funcao)}</span>` : ''}<span class="r"><span class="dica">autorizou em ${esc(p.desde)}</span>
    ${m.emUso === p.nome ? '<span style="color:var(--ok)">em uso</span>' : `<button class="peq" data-usarp="${esc(p.id)}">Usar</button>`}<button class="peq" data-apagarp="${esc(p.id)}">Apagar</button></span></div>`).join('')
    : '<p class="dica" style="margin:0">Nenhum cadastro guardado.</p>';
  if (m.msg) $('#rtPessoasMsg').textContent = m.msg;
  renderSeguirRapido(m);
}
// (0.1.48) atalho no Ao vivo: escolher na hora quem a câmera segue (ex.: o padre que vai pregar), sem ir à aba Câmera que segue
function renderSeguirRapido(m) {
  const l = m.lista || [];
  $('#seguirRapido').hidden = !l.length;
  $('#seguirRapidoLista').innerHTML = l.map(p => `<button class="peq${m.emUso === p.nome ? ' sel' : ''}" data-seguirp="${esc(p.id)}" title="A câmera do rastreio passa a seguir ${esc(p.nome)}">${esc(p.nome)}</button>`).join('')
    + `<button class="peq" data-seguirp="" title="A câmera para de seguir (fica onde está)">⏸ Parar</button>`;
  if (m.msg) $('#seguirRapidoMsg').textContent = m.msg;
}
$('#seguirRapidoLista').addEventListener('click', e => {
  const b = e.target.closest('[data-seguirp]'); if (!b) return;
  if (b.dataset.seguirp) { enviar({ tipo: 'rtUsarPessoa', id: b.dataset.seguirp, seguir: true }); }
  else enviar({ tipo: 'rtSeguir', sim: false });
});
$('#rtPessoasLista').addEventListener('click', e => {
  const u = e.target.closest('[data-usarp]'), a = e.target.closest('[data-apagarp]');
  if (u) enviar({ tipo: 'rtUsarPessoa', id: u.dataset.usarp });
  if (a) enviar({ tipo: 'rtApagarPessoa', id: a.dataset.apagarp });
});
$('#rtGuardarPessoa').onclick = () => enviar({ tipo: 'rtGuardarPessoa', nome: $('#rtPessoaNome').value, funcao: $('#rtPessoaFuncao').value });
$('#rtGuardados').addEventListener('toggle', () => { if ($('#rtGuardados').open) enviar({ tipo: 'rtPessoas' }); });