'use strict';
/*
 * (0.1.15) Aba ✂ Cortes: homilias em pé, transcrição (feita no computador pelo programa), sugestões de corte e o corte
 * com legenda. O vídeo toca de https://momentos.local/ (a pasta Momentos, só leitura). Quem transcreve e corta é o
 * programa (Motor\Cortes.cs). Usa do app.js: $, $$, esc, enviar.
 */
const CT = { videos: [], arquivo: '', falas: [], cand: [], ini: null, fim: null, pararEm: null };
const ctTempo = s => { s = Math.max(0, s || 0); const m = Math.floor(s / 60), r = Math.floor(s % 60); return `${m}:${String(r).padStart(2, '0')}`; };
const ctSeg = t => { t = (t || '').trim(); if (!t) return null; const p = t.split(':').map(Number); return p.some(isNaN) ? null : p.reduce((a, v) => a * 60 + v, 0); };

// (0.1.16) mensagem com link (ex.: a página para ativar a API do YouTube): o link abre no navegador e o texto dá para copiar
function ctMsg(t) {
  const el = $('#ctEstado');
  el.innerHTML = esc(t || '').replace(/https:\/\/[^\s<"]+/g, u => `<a href="#" data-link="${u}">abrir a página</a> <button class="peq" data-copiar="${u}" style="min-height:0;padding:2px 8px">copiar o link</button>`);
}
$('#ctEstado').addEventListener('click', e => {
  const a = e.target.closest('[data-link]'); if (a) { e.preventDefault(); enviar({ tipo: 'abrirLink', url: a.dataset.link }); return; }
  const c = e.target.closest('[data-copiar]');
  if (c) navigator.clipboard.writeText(c.dataset.copiar).then(() => c.textContent = '✔ copiado', () => prompt('Copie o link:', c.dataset.copiar));
});
// (0.1.27, backlog 21.1) cada vídeo: ☑ (no modo marcar) + o item + 🗑; ☁ = também está na nuvem
const ctChave = (nome, corte) => (corte ? 'c:' : 'h:') + nome;
const ctMb = b => !b ? '' : b >= 1073741824 ? (b / 1073741824).toLocaleString('pt-BR', { maximumFractionDigits: 1 }) + ' GB' : Math.max(1, Math.round(b / 1048576)) + ' MB';
const ctMarca = (nome, corte) => CT.marcar ? `<input type="checkbox" data-marca="${esc(ctChave(nome, corte))}" ${CT.marcados?.has(ctChave(nome, corte)) ? 'checked' : ''} title="Marcar para apagar">` : '';
const ctLixo = (nome, corte, origem) => `<button class="peq ct-lixo" data-lixo="${esc(nome)}" data-corte="${corte ? 1 : ''}" data-origem="${origem}" title="Apagar…">🗑</button>`;
// (0.1.43) "<vídeo> - corte 15m54-16m42.mp4" → base (o vídeo), rótulo "15:54 – 16:42" e duração "48 s" (igual ao Studio 1.0.5)
const ctHms = (h, m, s) => (+h || 0) * 3600 + (+m || 0) * 60 + (+s || 0);
const ctRelogio = t => { const h = Math.floor(t / 3600), m = Math.floor(t % 3600 / 60), s = t % 60; return (h ? h + ':' + String(m).padStart(2, '0') : m) + ':' + String(s).padStart(2, '0'); };
function ctPartesCorte(nome) {
  const sem = nome.replace(/\.mp4$/i, ''), i = sem.lastIndexOf(' - corte ');
  if (i < 0) return { base: 'Outros cortes', rotulo: sem, dur: '' };
  const base = sem.slice(0, i), resto = sem.slice(i + 9);
  const r = resto.match(/^(?:(\d+)h)?(\d+)m(\d+)-(?:(\d+)h)?(\d+)m(\d+)(.*)$/);
  if (!r) return { base, rotulo: resto, dur: '' };
  const a = ctHms(r[1], r[2], r[3]), b = ctHms(r[4], r[5], r[6]), d = Math.max(0, b - a);
  return { base, rotulo: `${ctRelogio(a)} – ${ctRelogio(b)}${r[7] ? ' ' + r[7].trim() : ''}`, dur: d >= 60 ? `${Math.floor(d / 60)} min ${d % 60 ? (d % 60) + ' s' : ''}`.trim() : d + ' s' };
}
// "Santa Missa · Natal … — Solenidade · 24_12 19h 0h32m31-0h50m46" → "Santa Missa · 24_12 19h" (o nome inteiro fica no title)
function ctBaseCurta(base) {
  const b = base.replace(/\s+\d+h\d+m\d+-\d+h\d+m\d+$/, '').trim(), p = b.split(' · ');
  return p.length >= 3 ? p[0] + ' · ' + p[p.length - 1] : b;
}
function ctRenderLista(m) {
  CT.videos = m.videos || [];
  $('#ctVideos').innerHTML = CT.videos.map(v => `<div class="ct-linha">${ctMarca(v.arquivo, false)}<button class="ct-item ${v.arquivo === CT.arquivo ? 'sel' : ''}" data-arq="${esc(v.arquivo)}">
      <b>${esc(v.nome)}</b><span class="dica">${esc(v.quando)} · ${v.transcrito ? `${v.candidatos} sugest${v.candidatos === 1 ? 'ão' : 'ões'}` : 'sem transcrição ainda'}${v.tamanho ? ' · ' + ctMb(v.tamanho) : ''}${v.nuvem ? ' · ☁ também na nuvem' : ''}</span></button>${ctLixo(v.arquivo, false, 'pc')}</div>`).join('')
    || '<p class="dica">Nenhuma homilia em pé ainda. Elas aparecem aqui depois da Missa (homilia gravada pelo Cast) ou pelo "➕ Trazer vídeo do computador…" acima.</p>';
  CT.cortes = m.cortes || []; CT.ytConectado = !!m.ytConectado; CT.ytEnviando = !!m.ytEnviando;
  // (0.1.43) cartões agrupados pelo vídeo de origem (o nome inteiro quebrava palavra por palavra na coluna estreita)
  const grupos = new Map();
  for (const c of CT.cortes) { const p = ctPartesCorte(c.nome); if (!grupos.has(p.base)) grupos.set(p.base, []); grupos.get(p.base).push({ c, p }); }
  $('#ctProntos').innerHTML = [...grupos].map(([base, itens]) => `<div class="ct-grupo">
      <div class="ct-grupo-tit" title="${esc(base)}">🎬 ${esc(ctBaseCurta(base))}</div>
      ${itens.map(({ c, p }) => `<div class="ct-linha ct-cartao">${ctMarca(c.nome, true)}<div class="ct-corpo" title="${esc(c.nome.replace(/\.mp4$/i, ''))}">
        <div class="ct-cartao-nome">✂ ${esc(p.rotulo)}</div>
        <div class="dica">${[p.dur, c.tamanho ? ctMb(c.tamanho) : '', c.nuvem ? '☁' : ''].filter(Boolean).join(' · ')}${c.yt ? ` · <a href="#" data-yt-abrir="${esc(c.nome)}" title="Abrir no YouTube Studio">▶ no YouTube (privado)</a>` : ''}</div>
        <div class="ct-botoes"><button class="peq" data-pub="${esc(c.nome)}">Publicar…</button><button class="peq" data-corte-som="${esc(c.nome)}" title="Acertar o som com a imagem (voz adiantada ou atrasada), sem refazer o corte">🔊</button>${ctLixo(c.nome, true, 'pc')}</div>
      </div></div>`).join('')}</div>`).join('') || '<p class="dica">Nenhum ainda.</p>';
  $('#ctNHom').textContent = CT.videos.length ? `(${CT.videos.length})` : '';
  $('#ctNCor').textContent = CT.cortes.length ? `(${CT.cortes.length})` : '';
  if (CT.pub) ctPubAtualizar();
  $('#ctModelo').hidden = !!m.temModelo;
  const sel = $('#ctMusica'), atual = sel.value || ctLs('ctMusica');
  const vin = (id, vazio) => { const s = $(id), at = s.value || ctLs(id); s.innerHTML = `<option value="">${vazio}</option>` + (m.vinhetas || []).map(x => `<option value="${esc(x)}" ${x === at ? 'selected' : ''}>${esc(x.replace(/\.[^.]+$/, ''))}</option>`).join(''); };
  vin('#ctAbertura', '— nenhuma —'); vin('#ctEncerramento', '— nenhum —');
  sel.innerHTML = '<option value="">— nenhuma —</option>' + (m.musicas || []).map(x => `<option value="${esc(x)}" ${x === atual ? 'selected' : ''}>${esc(x.replace(/\.[^.]+$/, ''))}</option>`).join('');
}
const ctLs = (k, v) => { try { if (v === undefined) return localStorage.getItem(k) || ''; localStorage.setItem(k, v); } catch { return ''; } };

function ctAbrir(arq) {
  CT.arquivo = arq; CT.falas = []; CT.cand = []; CT.ini = CT.fim = null;
  $$('#ctVideos .ct-item').forEach(b => b.classList.toggle('sel', b.dataset.arq === arq));
  $('#ctVideo').src = 'https://momentos.local/' + encodeURIComponent(arq);
  $('#ctFalas').innerHTML = '<p class="dica">Carregando…</p>'; $('#ctCandidatos').innerHTML = '';
  ctMarcar();
  enviar({ tipo: 'cortesAbrir', arquivo: arq });
}

function ctRenderTexto(m) {
  if (m.arquivo !== CT.arquivo) return;
  CT.falas = m.falas || []; CT.cand = (m.candidatos || []).filter(c => !ctDescartado(c));
  $('#ctSugBarra').hidden = !m.falas;
  if (!m.falas) {
    $('#ctFalas').innerHTML = '<p class="dica">Ainda sem transcrição. O Cast transcreve sozinho depois da Missa (com a live e a gravação desligadas), se o modelo de fala estiver baixado. Dá para marcar o trecho pelo vídeo e gerar o corte sem legenda.</p>';
    $('#ctCandidatos').innerHTML = '';
    return;
  }
  ctRenderCand();
  ctRenderFalas();
}
// (0.1.27, backlog 21.2) 👎 descartados ficam lembrados por homilia (não voltam nas próximas buscas)
const ctDescLer = () => { try { return JSON.parse(ctLs('ctDesc:' + CT.arquivo) || '[]'); } catch { return []; } };
const ctDescartado = c => ctDescLer().some(([a, b]) => Math.abs(a - c.I) < 0.5 && Math.abs(b - c.F) < 0.5);
function ctRenderCand(aviso = '') {
  $('#ctCandidatos').innerHTML = (aviso ? `<p class="dica" style="color:var(--ac)">${esc(aviso)}</p>` : '') + (CT.cand.map((c, k) => `<div class="ct-cand" data-k="${k}">
      <div class="linha" style="justify-content:space-between;align-items:center"><b>${ctTempo(c.I)}–${ctTempo(c.F)} · ${Math.round(c.F - c.I)} s</b>
        <span><button class="peq" data-a="ver">▶ Ver</button> <button class="peq" data-a="usar">Usar este trecho</button> <button class="peq" data-a="descartar" title="Tirar da lista (não volta nas próximas buscas desta homilia)">👎</button></span></div>
      <div class="dica">${esc(c.Motivo || '')}</div>
      <div class="ct-cand-txt">${esc(c.Texto)}</div></div>`).join('') || '<p class="dica">Nenhuma sugestão com essas escolhas. Troque a duração ou o assunto, ou marque o trecho na transcrição.</p>');
}
function ctSugPedir(novo) {
  if (!CT.arquivo || !CT.falas.length) return;
  const [min, max] = $('#ctSugDur').value.split('-').map(Number);
  const dentro = $('#ctSugDentro').checked;
  if (dentro && (CT.ini == null || CT.fim == null)) return alert('Marque antes o início e o fim do trecho onde procurar.');
  const excluir = [...ctDescLer(), ...(novo ? [] : CT.cand.map(c => [c.I, c.F]))];
  $('#ctCandidatos').insertAdjacentHTML('afterbegin', '<p class="dica" id="ctSugEsperar">🔎 procurando…</p>');
  enviar({ tipo: 'cortesSugerir', arquivo: CT.arquivo, novo, min, max, palavras: $('#ctSugPal').value, de: dentro ? CT.ini : null, ate: dentro ? CT.fim : null, excluir, quantos: 5 });
}
$('#ctSugProcurar').onclick = () => ctSugPedir(true);
$('#ctSugMais').onclick = () => ctSugPedir(false);
$('#ctSugPal').addEventListener('keydown', e => { if (e.key === 'Enter') ctSugPedir(true); });
window.chrome?.webview?.addEventListener('message', e => {
  const m = e.data; if (m?.tipo !== 'cortesMais' || m.arquivo !== CT.arquivo) return;
  const novos = (m.candidatos || []).filter(c => !ctDescartado(c));
  if (m.novo) CT.cand = novos;
  else CT.cand = [...CT.cand, ...novos].sort((a, b) => a.I - b.I);
  ctRenderCand(!novos.length ? (m.novo ? '' : 'Não achei mais trechos diferentes com essas escolhas.') : m.novo ? '' : `➕ ${novos.length} trecho${novos.length > 1 ? 's' : ''} a mais.`);
  ctRenderFalas();
});
function ctRenderFalas() {
  $('#ctFalas').innerHTML = CT.falas.map((f, i) => {
    const dentro = CT.ini != null && CT.fim != null && f.I >= CT.ini - 0.05 && f.F <= CT.fim + 0.05;
    const sug = CT.cand.some(c => f.I >= c.I - 0.05 && f.F <= c.F + 0.05);
    return `<div class="ct-fala ${dentro ? 'marcada' : ''} ${sug ? 'sug' : ''}" data-i="${i}"><span class="t">${ctTempo(f.I)}</span><span class="x">${esc(f.T)}</span></div>`;
  }).join('');
}
function ctMarcar() {
  $('#ctIni').value = CT.ini != null ? ctTempo(CT.ini) : '';
  $('#ctFim').value = CT.fim != null ? ctTempo(CT.fim) : '';
  const d = CT.ini != null && CT.fim != null ? CT.fim - CT.ini : 0;
  $('#ctDur').textContent = d > 0 ? `${Math.round(d)} s` + (d > 90 ? ' · longo (até 90 s alcança mais gente; o Reels aceita até 3 min)' : '') : '';
  if (typeof ctTotal === 'function') ctTotal();
  $$('#ctFalas .ct-fala').forEach(el => {
    const f = CT.falas[+el.dataset.i];
    el.classList.toggle('marcada', CT.ini != null && CT.fim != null && f.I >= CT.ini - 0.05 && f.F <= CT.fim + 0.05);
  });
}
function ctTocar(ini, fim) {
  const v = $('#ctVideo'); if (!v.src) return;
  v.currentTime = ini; CT.pararEm = fim; v.play().catch(() => {});
}

window.chrome?.webview?.addEventListener('message', e => {
  const m = e.data; if (!m || typeof m !== 'object') return;
  if (m.tipo === 'cortesLista') ctRenderLista(m);
  else if (m.tipo === 'cortesTexto') ctRenderTexto(m);
  else if (m.tipo === 'cortesMsg') ctMsg(m.texto);
  // o andamento (versão em pé, transcrição, corte) chega a cada segundo junto com o estado da transmissão
  else if (m.tipo === 'transmissao') { $('#ctGerar').disabled = !!m.ocupado; $('#ctBaixar').disabled = !!m.ocupado; if (m.vertical && m.vertical !== CT.ultVertical) { CT.ultVertical = m.vertical; $('#ctEstado').textContent = m.vertical; } }
});
$('nav [data-tela="cortes"]').addEventListener('click', () => enviar({ tipo: 'cortesLista' }));
$('#ctVideos').addEventListener('click', e => { const b = e.target.closest('[data-arq]'); if (b) ctAbrir(b.dataset.arq); });
$('#ctCandidatos').addEventListener('click', e => {
  const b = e.target.closest('[data-a]'), c = CT.cand[+e.target.closest('[data-k]')?.dataset.k]; if (!b || !c) return;
  if (b.dataset.a === 'descartar') {                 // (0.1.27) 👎
    ctLs('ctDesc:' + CT.arquivo, JSON.stringify([...ctDescLer(), [c.I, c.F]]));
    CT.cand = CT.cand.filter(x => x !== c); ctRenderCand(); ctRenderFalas();
    return;
  }
  if (b.dataset.a === 'ver') ctTocar(c.I, c.F);
  CT.ini = c.I; CT.fim = c.F; ctMarcar();
});
$('#ctFalas').addEventListener('click', e => {
  const el = e.target.closest('.ct-fala'); if (!el || e.target.isContentEditable) return;
  const f = CT.falas[+el.dataset.i];
  if (e.altKey) { ctTirarAdd([[f.I, f.F]]); return; }      // (0.1.26) Alt+clique: tira a frase do corte
  if (e.shiftKey && CT.ini != null) CT.fim = Math.max(f.F, CT.ini + 1);
  else { CT.ini = f.I; if (CT.fim == null || CT.fim <= f.I) CT.fim = null; $('#ctVideo').currentTime = f.I; }
  ctMarcar();
});
// corrigir o texto de uma frase (duplo clique; Enter ou sair do campo grava)
$('#ctFalas').addEventListener('dblclick', e => {
  const x = e.target.closest('.ct-fala')?.querySelector('.x'); if (!x) return;
  x.contentEditable = 'true'; x.focus();
});
$('#ctFalas').addEventListener('keydown', e => { if (e.key === 'Enter' && e.target.isContentEditable) { e.preventDefault(); e.target.blur(); } });
$('#ctFalas').addEventListener('focusout', e => {
  const x = e.target; if (!x.isContentEditable) return;
  x.contentEditable = 'false';
  const i = +x.closest('.ct-fala').dataset.i, t = x.textContent.trim();
  if (t && t !== CT.falas[i].T) { CT.falas[i].T = t; enviar({ tipo: 'corteFala', arquivo: CT.arquivo, i, texto: t }); }
});
$('#ctIni').onchange = () => { CT.ini = ctSeg($('#ctIni').value); ctMarcar(); };
$('#ctFim').onchange = () => { CT.fim = ctSeg($('#ctFim').value); ctMarcar(); };
$('#ctVer').onclick = () => { if (CT.ini != null) ctTocar(CT.ini, CT.fim ?? CT.ini + 60); };
$('#ctVideo').addEventListener('timeupdate', e => { if (CT.pararEm != null && e.target.currentTime >= CT.pararEm) { e.target.pause(); CT.pararEm = null; } });
$('#ctGerar').onclick = () => {
  if (!CT.arquivo) return alert('Escolha uma homilia à esquerda.');
  if (CT.ini == null || CT.fim == null || CT.fim - CT.ini < 3) return alert('Marque o início e o fim do trecho (clique e Shift+clique nas frases, ou escreva os tempos).');
  $('#ctAudio').pause();
  const tirar = ctTirarLer();
  if (tirar === null) return alert('Em "Tirar do meio", escreva início-fim separados por ponto e vírgula (ex.: 1:20,9-1:24,2; 2:05-2:07).');
  const nomes = [];
  for (const row of $$('.ct-trecho:has(.ctNm)')) {
    const nome = row.querySelector('.ctNm').value.trim(); if (!nome) continue;
    const t = ctSegDec(row.querySelector('.ctNt').value);
    if (t == null) return alert(`Escreva em que tempo aparece o nome "${nome}" (ex.: 0:00 ou 1:02).`);
    nomes.push({ nome, funcao: row.querySelector('.ctFn').value.trim(), t });
  }
  enviar({ tipo: 'corteGerar', arquivo: CT.arquivo, ini: CT.ini, fim: CT.fim, musica: $('#ctMusica').value, volume: +$('#ctVolume').value, abertura: $('#ctAbertura').value, encerramento: $('#ctEncerramento').value,
    tirar, nomes, brasao: $('#ctBrasao').checked, caber: $('#ctCaber').checked, somMs: Math.max(-1000, Math.min(1000, Math.round(+$('#ctSomMs').value || 0))) });
};

// (0.1.26, backlog 19) "Tirar do meio": "1:20,9-1:24,2; 2:05-2:07" ⇄ [[80.9, 84.2], [125, 127]]
const ctSegDec = t => { t = (t || '').trim().replace(',', '.'); if (!t) return null; const p = t.split(':').map(Number); return p.some(isNaN) ? null : p.reduce((a, v) => a * 60 + v, 0); };
const ctTempoDec = s => { const m = Math.floor(s / 60), r = s - m * 60; return `${m}:${r < 10 ? '0' : ''}${r.toFixed(1).replace('.', ',')}`; };
function ctTirarLer() {
  const txt = $('#ctTirar').value.trim(); if (!txt) return [];
  const out = [];
  for (const parte of txt.split(';').map(x => x.trim()).filter(Boolean)) {
    const [a, b] = parte.split('-').map(ctSegDec);
    if (a == null || b == null || b <= a) return null;
    out.push([a, b]);
  }
  return out.sort((x, y) => x[0] - y[0]);
}
function ctTirarAdd(lista) {
  const atual = ctTirarLer() || [];
  const todos = [...atual, ...lista].sort((x, y) => x[0] - y[0]);
  $('#ctTirar').value = todos.map(([a, b]) => `${ctTempoDec(a)}-${ctTempoDec(b)}`).join('; ');
  ctTotal();
}
// quanto fica o corte, já sem os pedaços (e as vinhetas não entram na conta: só o trecho)
function ctTotal() {
  const el = $('#ctTotal'); if (!el) return;
  if (CT.ini == null || CT.fim == null) { el.textContent = ''; return; }
  const tirar = ctTirarLer() || [];
  const fora = tirar.reduce((s, [a, b]) => s + Math.max(0, Math.min(b, CT.fim) - Math.max(a, CT.ini)), 0);
  const d = CT.fim - CT.ini - fora;
  el.textContent = `trecho: ${ctTempo(d)}${fora > 0 ? ` (sem ${Math.round(fora)} s tirados)` : ''}` + (d > 175 ? ' · com as vinhetas deve passar de 3 min' : '');
}
$('#ctTirar').addEventListener('input', ctTotal);
$('#ctPausas').onclick = () => {
  if (CT.ini == null || CT.fim == null) return alert('Marque antes o início e o fim do trecho.');
  if (!CT.falas.length) return alert('Este vídeo ainda não tem transcrição.');
  const novas = [];
  const fs = CT.falas.filter(f => f.F > CT.ini && f.I < CT.fim);
  for (let k = 0; k + 1 < fs.length; k++) {
    const gap = fs[k + 1].I - fs[k].F;
    if (gap > 1.5) novas.push([+(fs[k].F + 0.25).toFixed(1), +(fs[k + 1].I - 0.25).toFixed(1)]);
  }
  if (!novas.length) return alert('Não achei pausas de mais de 1,5 s neste trecho.');
  ctTirarAdd(novas);
};
$('#ctPasta').onclick = () => enviar({ tipo: 'cortesPasta' });
$('#ctBaixar').onclick = () => { if (confirm('Baixar o modelo de fala (ggml-medium-q5_0.bin, ~540 MB, do Hugging Face)?\nÉ baixado uma vez; depois a transcrição funciona sem internet e nada sai do computador.')) enviar({ tipo: 'cortesModelo' }); };
// (0.1.15) música de fundo: escolher, ouvir no volume do corte (toca junto com o vídeo, para sentir a mistura)
const ctVol = () => { const v = +$('#ctVolume').value; $('#ctVolumeTxt').textContent = v + '%'; $('#ctAudio').volume = Math.min(1, v / 100); ctLs('ctVolume', String(v)); };
$('#ctVolume').value = ctLs('ctVolume') || 10; ctVol();     // (0.1.26) 10% (era 15%): pedido de 01/12
$('#ctVolume').oninput = ctVol;
$('#ctMusica').onchange = () => { ctLs('ctMusica', $('#ctMusica').value); const a = $('#ctAudio'); a.pause(); a.removeAttribute('src'); $('#ctOuvir').textContent = '♪ Ouvir'; };
$('#ctOuvir').onclick = () => {
  const a = $('#ctAudio'), mus = $('#ctMusica').value; if (!mus) return alert('Escolha uma música (ou coloque músicas na pasta).');
  if (!a.paused) { a.pause(); $('#ctOuvir').textContent = '♪ Ouvir'; return; }
  a.src = 'https://momentos.local/' + encodeURIComponent('Músicas de fundo') + '/' + encodeURIComponent(mus); ctVol();
  a.play().catch(() => {}); $('#ctOuvir').textContent = '■ Parar';
};
$('#ctMusicasPasta').onclick = () => enviar({ tipo: 'cortesMusicasPasta' });
$('#ctVinhetasPasta').onclick = () => enviar({ tipo: 'cortesVinhetasPasta' });
['#ctAbertura', '#ctEncerramento'].forEach(id => $(id).onchange = () => ctLs(id, $(id).value));
// (0.1.38) sincronia som × imagem nos cortes (pedido de 21/12: a imagem vinha ~150 ms antes da fala)
$('#ctSomMs').value = ctLs('ctSomMs') || 150;
$('#ctSomMs').onchange = () => ctLs('ctSomMs', String(Math.max(-1000, Math.min(1000, Math.round(+$('#ctSomMs').value || 0)))));

// ---------- (0.1.16) publicar um corte ----------
function ctPubAtualizar() {
  const c = CT.cortes.find(x => x.nome === CT.pub);
  const b = $('#ctPubYt');
  b.disabled = !CT.ytConectado || CT.ytEnviando || !!c?.yt;
  b.textContent = c?.yt ? '✔ Já está no YouTube (privado)' : CT.ytEnviando ? '▶ enviando…' : '▶ YouTube (privado)';
  b.title = !CT.ytConectado ? 'Conecte a conta do YouTube em Ajustes › Transmissão' : 'O Cast envia o vídeo como Short PRIVADO; a equipe confere e publica no YouTube Studio';
}
$('#ctProntos').addEventListener('click', e => {
  const a = e.target.closest('[data-yt-abrir]');
  if (a) { e.preventDefault(); enviar({ tipo: 'corteYouTubeAbrir', nome: a.dataset.ytAbrir }); return; }
  const so = e.target.closest('[data-corte-som]'); if (so) return ctSomAbrir(so.dataset.corteSom);
  const b = e.target.closest('[data-pub]'); if (!b) return;
  CT.pub = b.dataset.pub;
  const base = CT.pub.replace(/\.mp4$/i, '').replace(/\s*-\s*corte\s+[\dmh-]+$/i, '').trim();
  $('#ctPubNome').textContent = '✂ ' + CT.pub.replace(/\.mp4$/i, '');
  $('#ctPubTitulo').value = base;
  $('#ctPubLegenda').value = `${base}\n\n${ctLs('ctPubFim') || '#homilia #evangelho #fé'}`;
  $('#ctPub').hidden = false; ctPubAtualizar();
  // a capa sai sozinha (frase do trecho, data da homilia); se já existe, só mostra
  $('#ctCapaImg').removeAttribute('src'); $('#ctCapaFrase').value = ''; $('#ctCapaData').value = '';
  enviar({ tipo: 'corteCapa', nome: CT.pub, encerramento: $('#ctEncerramento').value });
  $('#ctPub').scrollIntoView({ block: 'nearest' });
});
// o fim da legenda (as hashtags) fica lembrado para o próximo corte
const ctPubGuardarFim = () => { const p = $('#ctPubLegenda').value.split(/\n\s*\n/); if (p.length > 1) ctLs('ctPubFim', p[p.length - 1].trim()); };
$('#ctPubYt').onclick = () => {
  const titulo = $('#ctPubTitulo').value.trim(); if (!titulo) return alert('Escreva um título.');
  ctPubGuardarFim();
  if (!confirm(`Enviar "${titulo}" para o YouTube como Short PRIVADO?\nNinguém vê até alguém publicar no YouTube Studio.`)) return;
  CT.ytEnviando = true; ctPubAtualizar();
  enviar({ tipo: 'corteYouTube', nome: CT.pub, titulo, descricao: $('#ctPubLegenda').value });
};
const ctPubManual = onde => { ctPubGuardarFim(); enviar({ tipo: 'cortePublicar', nome: CT.pub, onde, legenda: $('#ctPubLegenda').value }); };
$('#ctPubMeta').onclick = () => ctPubManual('meta');
$('#ctPubStudio').onclick = () => ctPubManual('youtube');
$('#ctCapaRefazer').onclick = () => {
  if (!CT.pub) return;
  $('#ctCapaRefazer').disabled = true;
  enviar({ tipo: 'corteCapa', nome: CT.pub, encerramento: $('#ctEncerramento').value, frase: $('#ctCapaFrase').value.trim(), data: $('#ctCapaData').value.trim() });
};
window.chrome?.webview?.addEventListener('message', e => {
  const m = e.data; if (m?.tipo !== 'corteCapa' || m.nome !== CT.pub) return;
  if (m.frase != null) $('#ctCapaFrase').value = m.frase;
  if (m.data != null) $('#ctCapaData').value = m.data;
  $('#ctCapaImg').src = m.url; $('#ctCapaRefazer').disabled = false;
});
$('#ctPubFechar').onclick =() => { $('#ctPub').hidden = true; CT.pub = null; };

// ---------- (0.1.43) acertar o som de um corte pronto (igual ao Studio): assiste, muda os ms, aplica no próprio corte ----------
const ctSomSoltar = () => { const v = $('#ctSomVideo'); v.pause(); v.removeAttribute('src'); v.load(); };   // solta o arquivo para o Cast poder trocar
const ctSomVer = nome => { const v = $('#ctSomVideo'); v.src = 'https://momentos.local/Cortes/' + encodeURIComponent(nome) + '?v=' + Date.now(); v.load(); };
function ctSomAbrir(nome) {
  CT.som = nome;
  $('#ctSomNome').textContent = '🔊 ' + nome.replace(/\.mp4$/i, '');
  $('#ctSomMs').value = ctLs('ctSomMs') || '300';
  $('#ctSomFeito').textContent = '';
  $('#ctSomAplicar').disabled = false;
  ctSomVer(nome);
  $('#ctSom').hidden = false; $('#ctSom').scrollIntoView({ block: 'nearest' });
}
const ctSomPasso = d => { const i = $('#ctSomMs'); i.value = String((parseInt(i.value, 10) || 0) + d); };
$('#ctSomMenos').onclick = () => ctSomPasso(-50);
$('#ctSomMais').onclick = () => ctSomPasso(50);
$('#ctSomAplicar').onclick = () => {
  const ms = parseInt($('#ctSomMs').value, 10) || 0;
  if (!CT.som || !ms) return;
  if (Math.abs(ms) > 2000) return alert('Use até 2000 ms (2 segundos) para mais ou para menos.');
  ctLs('ctSomMs', String(ms));
  ctSomSoltar();
  $('#ctSomAplicar').disabled = true; $('#ctSomFeito').textContent = 'Acertando…';
  enviar({ tipo: 'corteSom', nome: CT.som, ms });
};
$('#ctSomFechar').onclick = () => { ctSomSoltar(); $('#ctSom').hidden = true; CT.som = null; };
// 🗑 do corte que está aberto aqui: fecha antes (o vídeo tocando prende o arquivo e o Cast não conseguiria apagar)
$('#ctProntos').addEventListener('click', e => { const l = e.target.closest('[data-lixo]'); if (l && l.dataset.lixo === CT.som) $('#ctSomFechar').click(); }, true);
window.chrome?.webview?.addEventListener('message', e => {
  const m = e.data; if (m?.tipo !== 'corteSomPronto') return;
  $('#ctSomAplicar').disabled = false;
  if (m.nome !== CT.som) return;
  $('#ctSomFeito').textContent = m.erro ? '⚠ ' + m.erro
    : `✔ Som ${m.ms > 0 ? 'atrasado' : 'adiantado'} ${Math.abs(m.ms)} ms. Assista; se ainda não bateu, aplique mais um ajuste (para desfazer, aplique ${-m.ms}).`;
  ctSomVer(CT.som);
});

// ---------- (0.1.16) ☁ homilias e cortes na nuvem ----------
const nhGb = b => (b / 1073741824).toLocaleString('pt-BR', { maximumFractionDigits: b < 1073741824 ? 2 : 1 });
const nhMb = b => b >= 1073741824 ? nhGb(b) + ' GB' : Math.round(b / 1048576) + ' MB';
let NH = null;
function nhRender(m) {
  NH = m;
  if (!m.conectado) {
    $('#nhEspaco').textContent = 'Conecte a conta Google em Ajustes › Nuvem para guardar as homilias e os cortes no Drive e cortar em casa.';
    $('#nhBarra').style.width = '0'; $('#nhLista').innerHTML = ''; $('#nhEstado').textContent = '';
    return;
  }
  const p = m.politica || {}, lim = (p.LimiteGb || 20) * 1073741824;
  if (m.erro) $('#nhEspaco').textContent = 'Não deu para ler a nuvem: ' + m.erro;
  else if (!m.lido) $('#nhEspaco').textContent = 'Lendo a nuvem…';
  else {
    const livre = m.limiteConta ? ` · a conta tem ${nhGb(m.limiteConta - m.usoConta)} GB livres de ${nhGb(m.limiteConta)} GB` : '';
    $('#nhEspaco').textContent = `O Cast usa ${nhMb(m.usoApp)} de ${p.LimiteGb} GB${livre} (lido ${m.lido})${m.email ? ' · conta ' + m.email : ''}`;
  }
  $('#nhAbrir').title = `Abre a pasta "Cast Momentos" no Google Drive com a conta ${m.email || 'conectada'}. Se aparecer "Acesso negado", o navegador está em outra conta: entre com ${m.email || 'a conta da paróquia'} (ou abra num perfil do Chrome que já use essa conta).`;
  const pc = Math.min(100, m.usoApp * 100 / lim);
  $('#nhBarra').style.width = pc + '%'; $('#nhBarra').style.background = pc >= 90 ? 'var(--vivo)' : pc >= 75 ? 'var(--av)' : 'var(--ac)';
  if (m.estado) $('#nhEstado').textContent = m.estado;
  const it = (a, corte) => `<div class="ct-linha">${ctMarca(a.nome, corte)}<div class="ct-item ct-corpo" style="cursor:default"><b>${corte ? '✂ ' : ''}${esc(a.nome.replace(/\.mp4$/i, '').replace(' (em pé)', ''))}</b>
      <span class="dica">${esc(a.quando)} · ${nhMb(a.tamanho)}${!corte ? (a.texto ? ' · com transcrição' : ' · sem transcrição') : ''}
      ${a.local ? ' · ✔ neste computador' : ` · <button class="peq" data-nh-baixar="${esc(a.nome)}" data-corte="${corte ? 1 : ''}" ${m.rodando ? 'disabled' : ''}>⬇ Baixar</button>`}</span></div>${ctLixo(a.nome, corte, 'nuvem')}</div>`;
  const h = (m.homilias || []).map(a => it(a, false)).join(''), c = (m.cortes || []).map(a => it(a, true)).join('');
  $('#nhLista').innerHTML = (h || c) ? h + c : (m.lido ? '<p class="dica">Nada na nuvem ainda. As homilias vão sozinhas depois da Missa (com a live e a gravação desligadas).</p>' : '');
  const nN = (m.homilias || []).length + (m.cortes || []).length;
  $('#ctNNuvem').textContent = nN ? `(${nN})` : '';
  if (!$('#nhPol').open) {
    $('#nhEnvHom').checked = p.EnviarHomilias !== false; $('#nhEnvCor').checked = p.EnviarCortes !== false;
    $('#nhLimite').value = p.LimiteGb ?? 20; $('#nhDiasHom').value = p.DiasHomilias ?? 30; $('#nhDiasCor').value = p.DiasCortes ?? 90;
  }
}
window.chrome?.webview?.addEventListener('message', e => {
  const m = e.data; if (!m || typeof m !== 'object') return;
  if (m.tipo === 'nuvemHomilias') nhRender(m);
  else if (m.tipo === 'transmissao' && m.nuvemCortes) {
    $('#nhEstado').textContent = m.nuvemCortes;
    $$('#nhLista [data-nh-baixar]').forEach(b => b.disabled = !!m.nuvemRodando);
  }
});
$('#nhAtualizar').onclick = () => { $('#nhEspaco').textContent = 'Lendo a nuvem…'; enviar({ tipo: 'nuvemHomLer' }); };
$('#nhAbrir').onclick = () => enviar({ tipo: 'nuvemHomAbrir' });
$('#nhLista').addEventListener('click', e => {
  const b = e.target.closest('[data-nh-baixar]'); if (!b) return;
  b.disabled = true; enviar({ tipo: 'nuvemHomBaixar', nome: b.dataset.nhBaixar, corte: !!b.dataset.corte });
});
$('#nhSalvar').onclick = () => enviar({
  tipo: 'nuvemHomPolitica', enviarHomilias: $('#nhEnvHom').checked, enviarCortes: $('#nhEnvCor').checked,
  limiteGb: Math.max(1, +$('#nhLimite').value || 20), diasHomilias: Math.max(0, Math.round(+$('#nhDiasHom').value || 0)), diasCortes: Math.max(0, Math.round(+$('#nhDiasCor').value || 0))
});
$('#nhEnviar').onclick = () => { $('#nhEstado').textContent = '☁ olhando o que falta enviar…'; enviar({ tipo: 'nuvemHomEnviarAgora' }); };
$('#nhLiberar').onclick = () => {
  const p = NH?.politica || {};
  if (confirm(`Mandar para a lixeira do Drive as homilias mais antigas (e depois os cortes) até o Cast ficar em 80% do limite de ${p.LimiteGb || 20} GB?\nDá para recuperar pela lixeira do Drive por 30 dias. Os arquivos deste computador não são apagados.`)) enviar({ tipo: 'nuvemHomLiberar' });
};

// ---------- (0.1.27, backlog 21.3) seções da esquerda que abrem e fecham (o Cast lembra) ----------
for (const d of $$('.ct-lado details[data-sec]')) {
  const k = 'ctSec:' + d.dataset.sec, v = ctLs(k);
  if (v) d.open = v === '1';
  d.addEventListener('toggle', () => ctLs(k, d.open ? '1' : '0'));
}
// botão dentro do título (↻, Abrir no Drive, Abrir os cortes): faz o que é dele sem abrir/fechar a seção
$('.ct-lado').addEventListener('click', e => { if (e.target.closest('summary button')) e.preventDefault(); });

// ---------- (0.1.27, backlog 21.1) 🗑 apagar: deste computador (Lixeira do Windows) e/ou da nuvem (lixeira do Drive) ----------
CT.marcar = false; CT.marcados = new Set();
const ctBaseH = nome => nome.replace(/\.mp4$/i, '').replace(' (em pé)', '');
// onde cada vídeo está: { nome, corte, pc, nuvem }
function ctOnde(nome, corte) {
  const pc = corte ? CT.cortes.some(c => c.nome === nome) : CT.videos.some(v => v.arquivo === nome);
  const nuvem = !!NH?.conectado && (corte ? (NH.cortes || []) : (NH.homilias || [])).some(a => a.nome === nome);
  return { nome, corte, pc, nuvem };
}
// cortes feitos de uma homilia: "<homilia> - corte 1m02-2m10.mp4"
const ctCortesDe = h => {
  const pre = ctBaseH(h) + ' - corte ';
  return [...new Set([...CT.cortes.map(c => c.nome), ...(NH?.cortes || []).map(a => a.nome)])].filter(n => n.startsWith(pre));
};
let ctApagando = null;
function ctAbrirApagar(lista, origem) {
  lista = lista.filter(x => x.pc || x.nuvem);
  if (!lista.length) return;
  ctApagando = lista;
  const nh = lista.filter(x => !x.corte).length, nc = lista.length - nh;
  const nomeDe = x => (x.corte ? '✂ ' : '') + ctBaseH(x.nome) + ` <span style="opacity:.7">(${[x.pc && 'computador', x.nuvem && 'nuvem'].filter(Boolean).join(' e ')})</span>`;
  $('#apLista').innerHTML = lista.slice(0, 30).map(x => `<div>${nomeDe(x)}</div>`).join('') + (lista.length > 30 ? `<div>… e mais ${lista.length - 30}</div>` : '');
  const temPc = lista.some(x => x.pc), temNuvem = lista.some(x => x.nuvem);
  const op = (id, tem, marcado, txt) => { const c = $(id); c.disabled = !tem; c.checked = tem && marcado; c.closest('label').classList.toggle('off', !tem); c.nextElementSibling.textContent = txt; };
  op('#apPc', temPc, origem !== 'nuvem', 'Deste computador (vai para a Lixeira do Windows)' + (temPc ? '' : ': não está aqui'));
  op('#apNuvem', temNuvem, origem !== 'pc', 'Da nuvem (vai para a lixeira do Google Drive: dá para recuperar por 30 dias)' + (temNuvem ? '' : NH?.conectado ? ': não está lá' : ': nuvem não conectada'));
  const juntos = [...new Set(lista.filter(x => !x.corte).flatMap(x => ctCortesDe(x.nome)))].filter(n => !lista.some(x => x.corte && x.nome === n));
  $('#apJuntoL').hidden = !juntos.length; $('#apJunto').checked = false;
  $('#apJuntoTxt').textContent = `Apagar também ${juntos.length === 1 ? 'o corte feito' : `os ${juntos.length} cortes feitos`} ${nh === 1 ? 'desta homilia' : 'destas homilias'} (de fábrica, os cortes ficam)`;
  $('#dlgApagar h3').textContent = `🗑 Apagar ${[nh && `${nh} homilia${nh > 1 ? 's' : ''}`, nc && `${nc} corte${nc > 1 ? 's' : ''}`].filter(Boolean).join(' e ')}`;
  $('#dlgApagar').showModal();
}
$('#apCancelar').onclick = () => $('#dlgApagar').close();
$('#apOk').onclick = () => {
  const pc = $('#apPc').checked, nuvem = $('#apNuvem').checked, junto = !$('#apJuntoL').hidden && $('#apJunto').checked;
  if (!pc && !nuvem) return alert('Marque de onde apagar: deste computador, da nuvem ou dos dois.');
  const itens = ctApagando.map(x => ({ nome: x.nome, corte: x.corte }));
  // o vídeo aberto no meio ou o corte no painel de publicar: solta antes (o arquivo não pode estar em uso)
  if (pc && itens.some(x => !x.corte && x.nome === CT.arquivo)) {
    const v = $('#ctVideo'); v.pause(); v.removeAttribute('src'); v.load();
    CT.arquivo = ''; CT.falas = []; CT.cand = []; $('#ctFalas').innerHTML = '<p class="dica">Escolha uma homilia à esquerda.</p>'; $('#ctCandidatos').innerHTML = '';
  }
  if (pc && CT.pub && (itens.some(x => x.corte && x.nome === CT.pub) || (junto && itens.some(x => !x.corte && ctCortesDe(x.nome).includes(CT.pub))))) { $('#ctPub').hidden = true; CT.pub = null; }
  $('#dlgApagar').close();
  ctMsg('🗑 apagando…');
  enviar({ tipo: 'cortesApagar', itens, pc, nuvem, cortesJunto: junto });
  ctMarcarSair();
};
document.addEventListener('click', e => {
  const b = e.target.closest('.ct-lado [data-lixo]'); if (!b) return;
  e.preventDefault();
  ctAbrirApagar([ctOnde(b.dataset.lixo, !!b.dataset.corte)], b.dataset.origem);
});
// ☑ marcar vários
function ctMarcarContar() {
  const n = CT.marcados.size;
  $('#ctApagarMarcados').textContent = `🗑 Apagar marcados (${n})`; $('#ctApagarMarcados').disabled = !n;
}
function ctMarcarRedesenhar() {
  enviar({ tipo: 'cortesLista' });                       // as listas voltam com (ou sem) as caixinhas
  if (NH) nhRender(NH);
}
function ctMarcarSair() {
  if (!CT.marcar) return;
  CT.marcar = false; CT.marcados.clear();
  $('#ctMarcarBarra').hidden = true; $('#ctMarcarBtn').hidden = false;
  ctMarcarRedesenhar();
}
$('#ctMarcarBtn').onclick = () => {
  CT.marcar = true; CT.marcados.clear();
  $('#ctMarcarBarra').hidden = false; $('#ctMarcarBtn').hidden = true;
  ctMarcarContar(); ctMarcarRedesenhar();
};
$('#ctMarcarSair').onclick = ctMarcarSair;
$('.ct-lado').addEventListener('change', e => {
  const k = e.target.dataset?.marca; if (!k) return;
  if (e.target.checked) CT.marcados.add(k); else CT.marcados.delete(k);
  // o mesmo vídeo aparece no computador e na nuvem: as duas caixinhas andam juntas
  $$('.ct-lado [data-marca]').forEach(c => { if (c.dataset.marca === k) c.checked = e.target.checked; });
  ctMarcarContar();
});
$('#ctApagarMarcados').onclick = () => ctAbrirApagar([...CT.marcados].map(k => ctOnde(k.slice(2), k[0] === 'c')), 'marcar');
window.chrome?.webview?.addEventListener('message', e => {
  const m = e.data; if (m?.tipo !== 'cortesApagado') return;
  ctMsg(m.texto);
});
