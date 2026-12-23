// (0.1.36) 🎙 Podcast — fase 1: programa, pessoas (até 4, cada uma com a sua câmera), pauta com cronômetro,
// abertura/já voltamos/encerramento (com vinhetas em vídeo) e gravação. As cenas têm id "pod-…" e ficam no
// grupo 🎙 Podcast do Ao vivo, longe das cenas da igreja. O desenho das telas e dos nomes é do Motor\Podcast.cs.
'use strict';

const POD = { cfg: null, atual: -1, inicioEpisodio: 0, inicioAssunto: 0, desvio: 0, sujo: false, webcams: [], ndi: [], janelas: [], telas: [], somEnt: [] };
// (0.1.40, backlog 32b) convidados de longe: o pedaço da janela da reunião que é de cada um (x,y,l,a em frações)
const POD_PEDACOS = [['', 'inteira'], ['0,0,0.5,1', 'metade esquerda'], ['0.5,0,0.5,1', 'metade direita'], ['0,0,0.5,0.5', '¼ em cima, esquerda'], ['0.5,0,0.5,0.5', '¼ em cima, direita'], ['0,0.5,0.5,0.5', '¼ embaixo, esquerda'], ['0.5,0.5,0.5,0.5', '¼ embaixo, direita'], ['0,0,0.3333,1', '⅓ esquerda'], ['0.3333,0,0.3334,1', '⅓ meio'], ['0.6667,0,0.3333,1', '⅓ direita']];
const podLs = (k, v) => { try { if (v === undefined) return localStorage.getItem(k); localStorage.setItem(k, v); } catch (_) {} return null; };

$('nav [data-tela="podcast"]').addEventListener('click', () => { podPedirCameras(); enviar({ tipo: 'podcastPedir' }); podEstado(); });
function podPedirCameras() { enviar({ tipo: 'capturas' }); enviar({ tipo: 'fontesNdi' }); enviar({ tipo: 'somEntradas' }); }
$('#podAtualizar').onclick = podPedirCameras;

window.chrome?.webview?.addEventListener('message', ev => {
  const m = ev.data; if (!m) return;
  if (m.tipo === 'podcast') podInfo(m);
  else if (m.tipo === 'capturas') { POD.webcams = m.webcams || []; POD.janelas = m.janelas || []; POD.telas = m.monitores || []; podCameras(); }
  else if (m.tipo === 'somEntradas') { POD.somEnt = m.lista || []; podSomReuniao(POD.sujo ? $('#podSomReuniao').value : (POD.cfg?.SomReuniao || '')); }
  else if (m.tipo === 'fontesNdi') { POD.ndi = m.lista || []; podCameras(); }
  else if (m.tipo === 'podcastMsg') $('#podMsg').textContent = m.texto || '';
  else if (m.tipo === 'podEscolhido') { podCampo(m.para, m.caminho); podMarcarSujo(); }
});

// ---------- formulário (Preparar) ----------
const nomeArq = c => (c || '').split(/[\\/]/).pop();
function podCampo(para, caminho) {
  const el = $(`#pod_${para}`); if (!el) return;
  el.dataset.caminho = caminho || '';
  el.textContent = caminho ? nomeArq(caminho) : '(nenhum)';
}
function podInfo(m) {
  POD.cfg = m.cfg; POD.atual = m.atual; POD.inicioEpisodio = m.inicioEpisodio; POD.inicioAssunto = m.inicioAssunto;
  POD.desvio = (m.agora || Date.now()) - Date.now();
  if (!POD.sujo) podPreencher();
  podPautaVivo(); podRelogios(); podEstado();
}
function podPreencher() {
  const c = POD.cfg || {};
  $('#podPrograma').value = c.Programa || ''; $('#podEpisodio').value = c.Episodio || '';
  $('#podCor').value = /^#[0-9a-f]{6}$/i.test(c.Cor || '') ? c.Cor : '#14213d';
  $('#podDespedida').value = c.Despedida || ''; $('#podProximo').value = c.Proximo || '';
  podCampo('fundo', c.Fundo); podCampo('videoAbertura', c.VideoAbertura); podCampo('videoEncerramento', c.VideoEncerramento);
  podRenderPessoas(c.Pessoas && c.Pessoas.length ? c.Pessoas : [{ Nome: '', Funcao: '', Camera: '' }]);
  podRenderPauta(c.Pauta || []);
  podSomReuniao(c.SomReuniao || '');
}
function podSomReuniao(v) {
  const s = $('#podSomReuniao'); if (!s) return;
  const ls = POD.somEnt.filter(d => /^(loop|wasapi):/.test(d.id));
  s.innerHTML = '<option value="">— sem som da reunião —</option>' + ls.map(d => `<option value="${esc(d.id)}">${d.id.startsWith('loop:') ? '🔁 ' : '🎤 '}${esc(d.nome)}</option>`).join('')
    + (v && !ls.some(d => d.id === v) ? `<option value="${esc(v)}">⚠ ${esc(v)} (não encontrada agora)</option>` : '');
  s.value = v || '';
}
function podOpcoesCamera(atual) {
  const grupos = [
    { rot: 'Câmera USB (Pixy, webcam)', itens: POD.webcams.map(x => ({ spec: x.spec, nome: '🎥 ' + x.nome })) },
    { rot: 'NDI (câmeras de rede, celular)', itens: POD.ndi.map(n => ({ spec: 'ndi:' + n, nome: '📡 ' + n })) },
    { rot: 'Janela (reunião: Meet, Teams, Zoom)', itens: POD.janelas.map(j => ({ spec: j.spec, nome: '🪟 ' + j.nome })) },
    { rot: 'Tela inteira', itens: POD.telas.map(j => ({ spec: j.spec, nome: '🖥 ' + j.nome })) },
  ];
  let html = '<option value="">— escolha a câmera —</option>' + grupos.filter(g => g.itens.length).map(g => `<optgroup label="${esc(g.rot)}">${g.itens.map(x => `<option value="${esc(x.spec)}">${esc(x.nome)}</option>`).join('')}</optgroup>`).join('');
  // a câmera guardada aparece mesmo se não estiver ligada agora
  if (atual && !grupos.some(g => g.itens.some(x => x.spec === atual))) html += `<option value="${esc(atual)}">⚠ ${esc(atual.replace(/^(webcam|ndi|janela|tela):/, '').replace(/\|.*/, ''))} (não encontrada agora)</option>`;
  return html;
}
function podCameras() { $$('#podPessoas .pod-cam').forEach(s => { const v = s.value || s.dataset.v || ''; s.innerHTML = podOpcoesCamera(v); s.value = v; }); }
function podRenderPessoas(ls) {
  $('#podPessoas').innerHTML = ls.map((p, i) => `<div class="pod-pessoa" data-i="${i}">
      <span class="pod-num">${i + 1}</span>
      <input class="pod-nome" placeholder="Nome (ex.: Pe. Laurindo)" value="${esc(p.Nome || '')}">
      <input class="pod-funcao" placeholder="Função (ex.: Pároco)" value="${esc(p.Funcao || '')}">
      <select class="pod-cam" data-v="${esc(p.Camera || '')}">${podOpcoesCamera(p.Camera || '')}</select>
      <select class="pod-pedaco" title="Convidado de longe: o pedaço da janela da reunião que é dele" data-v="${esc(p.Pedaco || '')}">${POD_PEDACOS.map(([v, n]) => `<option value="${v}">${n}</option>`).join('')}${p.Pedaco && !POD_PEDACOS.some(x => x[0] === p.Pedaco) ? `<option value="${esc(p.Pedaco)}">pedaço guardado</option>` : ''}</select>
      <button class="peq pod-tirar" title="Tirar esta pessoa">✕</button></div>`).join('');
  $$('#podPessoas .pod-cam, #podPessoas .pod-pedaco').forEach(s => s.value = s.dataset.v);
  $('#podMaisPessoa').disabled = ls.length >= 4;
}
function podRenderPauta(ls) {
  $('#podPauta').innerHTML = ls.map((p, i) => `<div class="pod-item" data-i="${i}">
      <span class="pod-num">${i + 1}</span>
      <input class="pod-tit" placeholder="Assunto" value="${esc(p.Titulo || '')}">
      <input class="pod-min" type="number" min="0" max="600" value="${p.Min ?? 5}" title="Minutos previstos"><span class="dica">min</span>
      <button class="peq pod-sobe" title="Subir">↑</button><button class="peq pod-tirar" title="Tirar">✕</button></div>`).join('')
    || '<div class="dica">Sem pauta ainda: acrescente os assuntos do episódio.</div>';
  podTotalPauta();
}
function podTotalPauta() {
  const t = $$('#podPauta .pod-min').reduce((s, x) => s + (+x.value || 0), 0);
  $('#podPautaTotal').textContent = t ? `previsto: ${t} min` : '';
}
const podLerPessoas = () => $$('#podPessoas .pod-pessoa').map(d => ({ Nome: d.querySelector('.pod-nome').value.trim(), Funcao: d.querySelector('.pod-funcao').value.trim(), Camera: d.querySelector('.pod-cam').value, Pedaco: d.querySelector('.pod-pedaco')?.value || '' }));
const podLerPauta = () => $$('#podPauta .pod-item').map(d => ({ Titulo: d.querySelector('.pod-tit').value.trim(), Min: Math.max(0, Math.min(600, +d.querySelector('.pod-min').value || 0)) }));
function podLer() {
  const c = POD.cfg || {};
  return {
    Programa: $('#podPrograma').value.trim() || 'Podcast', Episodio: $('#podEpisodio').value.trim(), Cor: $('#podCor').value,
    Fundo: $('#pod_fundo').dataset.caminho || '', Despedida: $('#podDespedida').value.trim(), Proximo: $('#podProximo').value.trim(),
    VideoAbertura: $('#pod_videoAbertura').dataset.caminho || '', VideoEncerramento: $('#pod_videoEncerramento').dataset.caminho || '',
    Nomes: c.Nomes ?? true, Assunto: c.Assunto ?? true, Logo: c.Logo ?? true,
    Pessoas: podLerPessoas(), Pauta: podLerPauta().filter(p => p.Titulo), SomReuniao: $('#podSomReuniao')?.value || '',
  };
}
function podMarcarSujo() { POD.sujo = true; $('#podSalvar').classList.add('on'); }
$('section[data-tela="podcast"] .pod-prep').addEventListener('input', e => { podMarcarSujo(); if (e.target.classList.contains('pod-min')) podTotalPauta(); });
$('section[data-tela="podcast"] .pod-prep').addEventListener('change', podMarcarSujo);
$('#podMaisPessoa').onclick = () => { const ls = podLerPessoas(); if (ls.length < 4) { ls.push({ Nome: '', Funcao: '', Camera: '' }); podRenderPessoas(ls); podMarcarSujo(); } };
$('#podPessoas').addEventListener('click', e => {
  if (!e.target.classList.contains('pod-tirar')) return;
  const ls = podLerPessoas(); ls.splice(+e.target.closest('.pod-pessoa').dataset.i, 1);
  podRenderPessoas(ls.length ? ls : [{ Nome: '', Funcao: '', Camera: '' }]); podMarcarSujo();
});
$('#podMaisAssunto').onclick = () => { const ls = podLerPauta(); ls.push({ Titulo: '', Min: 5 }); podRenderPauta(ls); podMarcarSujo(); $$('#podPauta .pod-tit').pop()?.focus(); };
$('#podPauta').addEventListener('click', e => {
  const d = e.target.closest('.pod-item'); if (!d) return;
  const ls = podLerPauta(), i = +d.dataset.i;
  if (e.target.classList.contains('pod-tirar')) ls.splice(i, 1);
  else if (e.target.classList.contains('pod-sobe') && i > 0) [ls[i - 1], ls[i]] = [ls[i], ls[i - 1]];
  else return;
  podRenderPauta(ls); podMarcarSujo();
});
for (const para of ['fundo', 'videoAbertura', 'videoEncerramento']) {
  $(`#podEsc_${para}`).onclick = () => enviar({ tipo: 'podEscolher', para });
  $(`#podTira_${para}`).onclick = () => { podCampo(para, ''); podMarcarSujo(); };
}
function podEnviar(tipo) {
  const cfg = podLer();
  if (tipo === 'podcastMontar' && !cfg.Pessoas.some(p => p.Camera)) return $('#podMsg').textContent = 'Escolha a câmera de ao menos uma pessoa.';
  enviar({ tipo, cfg }); POD.sujo = false; $('#podSalvar').classList.remove('on');
  if (tipo === 'podcastSalvar') $('#podMsg').textContent = 'Salvo. As telas já mudaram; para mudar pessoas e câmeras nas cenas, monte de novo.';
}
$('#podSalvar').onclick = () => podEnviar('podcastSalvar');
$('#podMontar').onclick = () => podEnviar('podcastMontar');

// ---------- no ar ----------
const POD_ORDEM = ['pod-vinheta', 'pod-abertura', 'pod-todos', 'pod-p1', 'pod-p2', 'pod-p3', 'pod-p4', 'pod-volta', 'pod-fim', 'pod-vinheta-fim'];
const podCenas = () => (E.cenas || []).filter(c => (c.id || '').startsWith('pod-')).sort((a, b) => POD_ORDEM.indexOf(a.id) - POD_ORDEM.indexOf(b.id));
const podLigada = qual => {
  const ok = qual === 'nomes' ? id => id.startsWith('pod-nome') : qual === 'assunto' ? id => id === 'pod-assunto' : id => id === 'pod-logo';
  return podCenas().some(c => (c.camadas || []).some(k => ok(k.id || '') && k.ligada));
};
const podTem = qual => podCenas().some(c => (c.camadas || []).some(k => qual === 'nomes' ? (k.id || '').startsWith('pod-nome') : k.id === 'pod-' + qual));
function podEstado() {
  const sec = $('section[data-tela="podcast"]'); if (!sec || sec.hidden) return;
  const cs = podCenas();
  const aviso = c => c.estado && !/^(ok|abrindo|em espera)$/.test(c.estado) ? c.estado : '';
  $('#podCenas').innerHTML = cs.length ? cs.map(c => `<button class="trn-cena ${c.id === E.programa ? 'pg' : ''}" data-id="${esc(c.id)}" title="${esc(aviso(c) || 'Pôr no ar')}">
      <b>${esc((c.nome || '').replace(/^🎙\s*/, ''))}</b>${aviso(c) ? `<span class="dica">${esc(aviso(c))}</span>` : ''}</button>`).join('')
    : '<div class="dica">Preencha ao lado e clique em <b>🎙 Montar as cenas</b>.</div>';
  const pg = (E.cenas || []).find(c => c.id === E.programa);
  $('#podNoAr').textContent = pg ? 'no ar: ' + pg.nome : '';
  for (const q of ['nomes', 'assunto', 'logo']) { const b = $('#podTg_' + q); b.classList.toggle('on', podLigada(q)); b.disabled = !podTem(q); }
  $('#podComecar').disabled = !cs.length; $('#podEncerrar').disabled = !cs.some(c => c.id === 'pod-fim');
  $('#podGravarJunto').checked = podLs('podGravar') !== '0';
}
$('#podCenas').addEventListener('click', e => { const b = e.target.closest('.trn-cena'); if (b) enviar({ tipo: 'direto', id: b.dataset.id }); });
for (const q of ['nomes', 'assunto', 'logo']) $('#podTg_' + q).onclick = () => enviar({ tipo: 'podcastLigar', qual: q, ligada: !podLigada(q) });
$('#podSaida').onclick = () => enviar({ tipo: 'janelaSaida' });
$('#podGravarJunto').onchange = () => podLs('podGravar', $('#podGravarJunto').checked ? '1' : '0');
$('#podComecar').onclick = () => enviar({ tipo: 'podcastComecar', gravar: $('#podGravarJunto').checked });
$('#podEncerrar').onclick = () => enviar({ tipo: 'podcastEncerrar' });

// pauta ao vivo
function podPautaVivo() {
  const ls = POD.cfg?.Pauta || [];
  $('#podPautaVivo').innerHTML = ls.length ? ls.map((p, i) => `<button class="pod-pv ${i === POD.atual ? 'agora' : i < POD.atual ? 'feito' : ''}" data-i="${i}">
      <span class="pod-num">${i + 1}</span><span class="pod-pvt">${esc(p.Titulo)}</span><span class="pod-pvm" ${i === POD.atual ? 'id="podRelAssunto"' : ''}>${p.Min ? p.Min + ' min' : ''}</span></button>`).join('')
    : '<div class="dica">Sem pauta. Monte a pauta ao lado (passo 3).</div>';
}
$('#podPautaVivo').addEventListener('click', e => { const b = e.target.closest('.pod-pv'); if (b) enviar({ tipo: 'podcastPauta', acao: 'ir', n: +b.dataset.i }); });
$('#podAnt').onclick = () => enviar({ tipo: 'podcastPauta', acao: 'anterior' });
$('#podProx').onclick = () => enviar({ tipo: 'podcastPauta', acao: 'proximo' });
$('#podEsconder').onclick = () => enviar({ tipo: 'podcastPauta', acao: 'ir', n: -1 });

const podHms = ms => { const s = Math.max(0, Math.floor(ms / 1000)), h = Math.floor(s / 3600), m = Math.floor(s / 60) % 60, x = s % 60; return (h ? h + ':' + String(m).padStart(2, '0') : String(m).padStart(2, '0')) + ':' + String(x).padStart(2, '0'); };
function podRelogios() {
  const agora = Date.now() + POD.desvio, ls = POD.cfg?.Pauta || [];
  const prev = ls.reduce((s, p) => s + (p.Min || 0), 0);
  $('#podRelEp').textContent = POD.inicioEpisodio ? podHms(agora - POD.inicioEpisodio) + (prev ? ' de ' + prev + ' min' : '') : 'não começou';
  const el = $('#podRelAssunto');
  if (el && POD.atual >= 0 && POD.inicioAssunto) {
    const p = ls[POD.atual], gasto = agora - POD.inicioAssunto, lim = (p?.Min || 0) * 60000;
    el.textContent = podHms(gasto) + (lim ? ' / ' + p.Min + ' min' : '');
    el.classList.toggle('passou', !!lim && gasto > lim);
  }
}
setInterval(() => { if (!$('section[data-tela="podcast"]').hidden) podRelogios(); }, 1000);
