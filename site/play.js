// The pieces of the app on the page that visitors can use. Nothing real runs: each keeps a little state of its own, all of
// one made-up project, a bakery's site. As in the app, every click is a command (data-run), so the prompt at the bottom of
// the page takes the same ones for the piece its section shows. index.html reads them from window.plays.
window.plays = {};
(() => {
  const $ = (s, from = document) => from.querySelector(s);
  const esc = s => String(s).replace(/[&<>"]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' })[c]);
  const many = (n, what) => `${n} ${what}${n === 1 ? '' : 's'}`;
  const list = names => names.map(f => '/' + f).join(', ');
  const last = path => path.split('/').at(-1), above = path => path.includes('/') ? path.slice(0, path.lastIndexOf('/')) : null;
  const under = (path, top) => path === top || path.startsWith(top + '/');

  // ---- the project ----
  const site = [
    ['Banner', 'An offer above the home page.', ['css/banner.css', 'js/banner.js']],
    ['Components', 'Parts that the pages share.', []],
    ['Components/Button', 'One look for every button.', ['js/button.js']],
    ['Components/Hero', 'The first thing visitors see.', ['js/hero.js']],
    ['Components/Image', 'Photos that fit any screen.', ['js/image.js']],
    ['Contact', 'A form, opening hours and directions.', ['js/contact.js', 'js/map.js']],
    ['Menu', 'Breads, cakes and their prices.', ['js/menu.js', 'js/prices.js']],
  ].map(([path, about, files]) => ({ path, about, files }));
  const links = [['js/hero.js', 'js/button.js'], ['js/hero.js', 'js/image.js'], ['js/menu.js', 'js/image.js'], ['js/menu.js', 'js/prices.js'], ['js/contact.js', 'js/button.js'], ['js/contact.js', 'js/map.js']];
  const all = site.map(f => f.path);
  const owners = () => Object.fromEntries(site.flatMap(f => f.files.map(x => [x, f.path])));
  /** The features whose files a feature's own files use. */
  const usedBy = (path, owner) => [...new Set(links.filter(([a, b]) => owner[a] === path && owner[b] !== path).map(([, b]) => owner[b]))];
  const usersOf = (path, owner) => [...new Set(links.filter(([a, b]) => owner[b] === path && owner[a] !== path).map(([a]) => owner[a]))];
  /** A feature as someone types it: /Components/Hero, components/hero or just Hero. */
  const find = (typed, among = all) => {
    const t = typed.replace(/^\//, '').toLowerCase();
    const it = among.find(f => f.toLowerCase() === t) ?? among.find(f => last(f).toLowerCase() === t);
    if (!it) throw typed ? `There's no feature ${typed} here. There are ${list(among)}.` : 'Which feature? For example /' + among[0] + '.';
    return it;
  };
  const agents = {
    claude: { name: 'Claude Code', models: ['fable', 'opus', 'sonnet', 'haiku'], efforts: ['low', 'medium', 'high', 'xhigh', 'max'], note: 'Each allows that command with any arguments. Claude Code may always edit the solution\'s files; any other command is refused.' },
    codex: { name: 'Codex', models: ['gpt-6.3-astra', 'gpt-6.2-sol', 'gpt-6.1-terra', 'gpt-6-luna'], efforts: ['low', 'medium', 'high', 'xhigh', 'max', 'ultra'], note: 'Codex is told to run only these, but doesn\'t enforce it: what holds it back is its own sandbox, where commands can only change files in the solution\'s folder and can\'t use the network.' },
    antigravity: { name: 'Antigravity', models: ['gemini-4-neon', 'gemini-4-carbon', 'gemini-helium', 'gemini-4-hydrogen'], efforts: ['low', 'medium', 'high', 'xhigh', 'max'], note: 'Each allows that command with plain arguments. Antigravity may always edit the solution\'s files; other commands are refused, unless your own Antigravity settings allow them or its sandbox runs them.' },
    local: { name: 'Local model', text: 'the local model', works: 'Qwen4-35B-A3B', server: 'Lemonade', models: ['Qwen4-35B-A3B-GGUF'], efforts: [], note: 'Each allows that command with any arguments. The model may always edit the solution\'s files; any other command is refused, and it can reach nothing outside the task\'s folder. Lemonade runs the model on your computer, and spaice itself does the agent\'s part.' },
  };
  const redraw = {};      // each piece's own drawing, by its section
  let agent = 'claude';   // chosen under "Choice not Lock-in", and named by the others
  const who = () => agents[agent].works ?? agents[agent].name;

  // ---- what the app draws with ----
  const icons = {
    working: '<path fill="currentColor" stroke="none" d="M6 3.6A.9.9 0 0 1 7.4 2.9L16.4 9.2A1 1 0 0 1 16.4 10.8L7.4 17.1A.9.9 0 0 1 6 16.4Z"/>',
    waiting: '<path d="M17.5 10A7.5 7.5 0 1 1 2.5 10 7.5 7.5 0 1 1 17.5 10ZM10 5.6v4.8l3 1.8"/>',
    you: '<path d="M4 3.5h12A1.5 1.5 0 0 1 17.5 5v7.5A1.5 1.5 0 0 1 16 14h-6l-4 3.5V14H4a1.5 1.5 0 0 1-1.5-1.5V5A1.5 1.5 0 0 1 4 3.5ZM6.5 7.2h7M6.5 10.3H11"/>',
    clash: '<path d="M10 2.8l8 14H2ZM10 8v3.8M10 14.2v.2"/>',
    done: '<path d="M3.5 10.8L7.8 15l8.7-9.5"/>',
  };
  const says = { working: 'at work', waiting: 'waiting', you: 'for you', clash: 'same places', done: 'done' };
  const icon = kind => `<svg class="ic ${kind}" viewBox="0 0 20 20" role="img" aria-label="${says[kind]}">${icons[kind]}</svg>`;
  const chevron = open => `<svg class="chev${open ? ' open' : ''}" viewBox="0 0 12 12" aria-hidden="true"><path d="M4 2l4 4-4 4"/></svg>`;
  const btn = (text, run, { main, off, tip } = {}) => `<button type="button" class="b${main ? ' main' : ''}" data-run="${esc(run)}"${off ? ' disabled' : ''}${tip ? ` title="${esc(tip)}"` : ''}>${text}</button>`;
  const tick = (mark, run, name) => `<button type="button" class="tick ${{ x: 'on', '~': 'some', ' ': '' }[mark]}" role="checkbox" aria-checked="${{ x: 'true', '~': 'mixed', ' ': 'false' }[mark]}" aria-label="${esc(name)}" data-run="${esc(run)}">[<i>${mark}</i>]</button>`;
  const radio = (on, text, run) => `<button type="button" class="radio${on ? ' on' : ''}" role="radio" aria-checked="${on}" data-run="${esc(run)}"><i>${on ? '(•)' : '( )'}</i> ${text}</button>`;
  const pick = (run, options, chosen, label) => `<select aria-label="${esc(label)}" data-run="${esc(run)} ">${options.map(([value, text]) => `<option value="${esc(value)}"${value === chosen ? ' selected' : ''}>${esc(text)}</option>`).join('')}</select>`;
  const blade = (name, title, sub, content, buttons = '') => `<section class="bl ${name}" aria-label="${title}"><header><b>${title}</b>${sub ? `<p>${sub}</p>` : ''}${buttons ? `<div class="bs">${buttons}</div>` : ''}</header>${content}</section>`;
  /** The features as a tree: `row` gives what goes before the name, after it, and at the right. */
  const tree = (features, open, picked, row, go = f => '/cd /' + f) => `<div class="rows" data-scroll="tree">${features.filter(f => { for (let up = above(f); up; up = above(up)) if (open.has(up)) return false; return true; }).map(f => {
    const { before = '', after = '', right = '' } = row(f), kids = features.some(x => above(x) === f), shut = open.has(f);
    return `<div class="row${f === picked ? ' on' : ''}" style="--deep:${f.split('/').length - 1}" data-path="${f}">${kids ? `<button type="button" class="fold" aria-expanded="${!shut}" aria-label="${last(f)}" data-fold="${f}">${chevron(!shut)}</button>` : '<span class="fold"></span>'}${before}<button type="button" class="name" data-run="${esc(go(f))}"${f === picked ? ' aria-current="true"' : ''}>${last(f)}</button>${after}<em>${right}</em></div>`;
  }).join('')}</div>`;

  // ---- one piece: its state is in `make`, which gives { start, view, commands } and, if it needs them, hint, plain, input, folded, drawn ----
  const play = (id, make) => {
    const box = $(`#${id} .play`);
    if (!box) return;
    box.innerHTML = '<div class="stuff"></div><div class="echo"><p role="status"></p><button type="button" class="b again">↺ Start over</button></div>';
    const stuff = $('.stuff', box), echo = $('p', box);
    let timers = [];
    const draw = () => {
      const at = stuff.contains(document.activeElement) ? document.activeElement : null, keep = at && (at.dataset.run ?? at.dataset.fold ?? at.dataset.input), typing = at?.matches('input,textarea');
      const place = at && [...stuff.querySelectorAll('button,select,input')].indexOf(at), rolled = [...stuff.querySelectorAll('[data-scroll]')].map(e => [e.dataset.scroll, e.scrollTop]);
      stuff.innerHTML = part.view();
      for (const [name, top] of rolled) { const e = $(`[data-scroll="${name}"]`, stuff); if (e) e.scrollTop = top; }
      if (at) {   // what had the focus is drawn anew: give it back, or to what took its place
        const now = [...stuff.querySelectorAll('button,select,input')];
        const same = now.find(e => (e.dataset.run ?? e.dataset.fold ?? e.dataset.input) === keep && !e.disabled) ?? now.slice(0, place + 1).findLast(e => !e.disabled) ?? now.find(e => !e.disabled);
        if (typing && same?.dataset.input === keep) same.replaceWith(at);
        (typing && at.isConnected ? at : same)?.focus({ preventScroll: true });
      }
      part.drawn?.(stuff);
    };
    const later = (time, what) => timers.push(setTimeout(() => { what(); draw(); }, time));
    const halt = () => { timers.forEach(clearTimeout); timers = []; };
    const tell = (line, text, bad) => {
      echo.innerHTML = line ? `<span class="cmd">› ${esc(line)}</span>` : '';
      if (text) echo.insertAdjacentHTML('beforeend', `<span class="${bad ? 'bad' : ''}">${text}</span>`);
    };
    const part = make({ later, halt, tell });
    const own = line => line[0] === '!' ? '!' : line.split(/\s/)[0];
    /** Runs one command; its answer is HTML. Throws what went wrong as text, and gives null for a command that isn't this piece's. */
    const run = line => {
      const name = own(line), command = part.commands[name] ?? (line[0] !== '/' && line[0] !== '!' ? part.plain && ['', part.plain] : null);
      if (!command) return null;
      const rest = command[1] === part.plain ? line : line.slice(name.length).trim();
      try { const text = command[1](rest) ?? ''; if (text === null) return null; tell(line, text); return text; }
      catch (e) { if (typeof e !== 'string') throw e; tell(line, esc(e), true); throw e; }
      finally { draw(); }
    };
    const click = line => { try { for (const one of line[0] === '!' ? [line] : line.split('; ')) run(one); } catch (e) { if (typeof e !== 'string') throw e; } };
    const start = () => { halt(); part.start(); tell('', part.hint); draw(); };
    box.addEventListener('click', e => {
      const b = e.target.closest('button');
      if (!b || b.disabled) return;
      if (b.matches('.again')) { start(); return; }
      if (b.dataset.fold !== undefined) { part.folded(b.dataset.fold); draw(); }
      else if (b.dataset.run) click(b.dataset.run);
    });
    box.addEventListener('change', e => { if (e.target.matches('select[data-run]')) click(e.target.dataset.run + e.target.value); });
    box.addEventListener('input', e => { if (e.target.dataset.input && !e.isComposing) { part.input(e.target.dataset.input, e.target.value); draw(); } });
    box.addEventListener('submit', e => { e.preventDefault(); const b = $('.b.main', e.target); if (b && !b.disabled) click(b.dataset.run); });
    redraw[id] = draw;
    start();
    window.plays[id] = { run, plain: !!part.plain, commands: Object.fromEntries(Object.entries(part.commands).map(([name, [what, , args]]) => [name, [what, args]])) };
    return { box, stuff, click, part };
  };
  /** A set of folded rows, and what a click on an arrow does to it. */
  const folding = shut => path => { shut.has(path) ? shut.delete(path) : shut.add(path); };

  // ---- Reuse not Rebuild: a task's plan ----
  play('reuse', ({ later, halt }) => {
    let s, shut;
    const own = 'Components/Hero', there = all.filter(f => f !== 'Components/Image');
    const others = () => s.parts.filter(p => p.in !== own), mine = () => s.parts.find(p => p.in === own);
    const features = () => s.made ? [...new Set([...there, ...s.parts.map(p => p.in)])].sort() : there;
    const next = () => {
      const left = others().filter(p => p.state !== 'done');
      if (!left.length) { mine().state = 'working'; later(2600, () => { mine().state = 'you'; s.phase = 'built'; }); return; }
      left.forEach((p, i) => { p.state = 'working'; later(1700 + 900 * i, () => { p.state = 'done'; if (others().every(x => x.state === 'done')) next(); }); });
    };
    const reviewing = () => { if (s.phase !== 'plan') throw 'There is no plan to answer now. Start over to see it again.'; };
    const card = () => `<div class="card"><b>Where this work goes</b>
      <p class="meta">Each part in another feature becomes its own task there, recorded when the agent finishes it. Parts that don't need each other are built at the same time; this task comes last and builds on them.</p>
      ${s.parts.map((p, i) => `<div class="part"><div><span>${i + 1}. /${p.in}</span>${p.fresh ? '<i class="new">new feature</i>' : p.in === own ? '<i class="this">this task</i>' : ''}</div>
        ${p.fresh ? `<p class="meta">${p.about}</p>` : ''}<p>${p.work}</p>
        ${p.in === own ? '' : `<label class="put">Put it in ${pick(`/plan move ${i + 1}`, [...(p.fresh ? [['/' + p.in, `/${p.in}  (new)`]] : []), ...there.map(f => ['/' + f, '/' + f])], '/' + p.in, `Put it in, for /${p.in}`)}</label>`}
        <p class="meta">${p.in === own ? (others().length ? `Uses ${list([...new Set(others().map(x => x.in))])}<br>Begins when the others are done` : 'Begins right away') : 'Begins right away'}</p></div>`).join('')}
      <div class="bs end">${btn('× Cancel', '/plan cancel', { tip: 'Drop this task: nothing has been made' })}${btn('All in Hero', '/plan here', { tip: 'Ignore the plan: do all of it in this feature' })}${btn('✔ Go ahead', '/plan go', { main: true, tip: 'Make the new features and the parts’ tasks, and build them' })}</div></div>`;
    const progress = () => `<div class="card"><b>${s.phase === 'done' ? 'Recorded' : s.phase === 'built' ? 'Built, and waiting for you' : s.phase === 'stopped' ? 'Stopped' : 'Building'}</b>
      ${s.parts.map((p, i) => `<div class="part"><div><span>${i + 1}. /${p.in}</span><i class="${p.state ?? 'waiting'}">${icon(p.state ?? 'waiting')} ${{ working: who() + ' is working', done: 'recorded', you: 'edits not recorded yet' }[p.state] ?? 'waits'}</i></div><p>${p.work}</p></div>`).join('')}
      <div class="bs end">${s.phase === 'building' ? btn('× Stop the plan', '/stop') : s.phase === 'stopped' ? btn('↵ Continue the plan', '/plan next', { main: true }) : s.phase === 'built' ? btn('✔ Mark as done', '/done', { main: true }) : ''}</div></div>`;
    return {
      hint: 'Move a part somewhere else, or go ahead. Every click is a command: you can type them at the bottom of the page too.',
      start() {
        shut = new Set();
        s = { phase: 'plan', made: false, parts: [
          { in: 'Components/Image', fresh: true, about: 'Photos that fit any screen.', work: 'Build an image component' },
          { in: 'Components/Button', work: 'Add a large size to the button' },
          { in: own, work: 'Build the hero with a photo, a title and the large button' }] };
      },
      view: () => `<div class="blades two">${blade('chat', 'Chat', 'Task · ' + { plan: 'plan to review', building: 'being built', stopped: 'stopped', built: 'edits not recorded yet', done: 'done', dropped: 'dropped' }[s.phase],
        `<div class="talk"><p class="who">You</p><p>Add a hero to the home page: a photo, a title and a large button.</p>${s.phase === 'plan' ? card() : s.phase === 'dropped' ? '<p class="meta">The task is gone, and nothing was made.</p>' : progress()}</div>`)}
        ${blade('features', 'Features', 'In site', tree(features(), shut, own, f => {
          const here = s.parts.filter(p => p.in === f && s.made && p.state && p.state !== 'done').map(p => p.state);
          return { before: '', after: here.map(icon).join('') + (s.made && s.parts.some(p => p.in === f && p.fresh) ? '<i class="new">new</i>' : ''), right: s.parts.filter(p => p.in === f && (s.made && p.state === 'done' || f === own && s.phase !== 'dropped')).length || '' };
        }, () => '/plan'))}</div>`,
      folded: path => folding(shut)(path),
      commands: {
        '/plan': ['Answers the plan: go, here, cancel, or move 1 /Menu', to => {
          const [what, n, where] = to.split(/\s+/);
          if (!what) return s.phase === 'plan' ? `${many(others().length, 'part')} in other features, then this task.` : 'It is ' + { building: 'being built', stopped: 'stopped', built: 'built', done: 'done', dropped: 'dropped' }[s.phase] + '.';
          if (what === 'next') { if (s.phase !== 'stopped') throw 'The plan isn’t stopped.'; s.phase = 'building'; next(); return 'Carries on.'; }
          if (!['go', 'here', 'cancel', 'move'].includes(what)) throw 'Say /plan go, /plan here, /plan cancel or /plan move <number> <feature>.';
          reviewing();
          if (what === 'cancel') { s.phase = 'dropped'; return 'Dropped. Nothing had been made.'; }
          if (what === 'move') {
            const p = s.parts[+n - 1];
            if (!p || p.in === own) throw `Which part? ${others().map(x => s.parts.indexOf(x) + 1).join(' or ')}.`;
            const to = p.fresh && (where ?? '').replace(/^\//, '') === p.in ? p.in : find(where ?? '', there);
            if (to === own) { s.parts = s.parts.filter(x => x !== p); mine().work += '. ' + p.work + ' in it'; return 'That part is done with this task now.'; }
            const twin = s.parts.find(x => x !== p && x.in === to);
            if (twin) { twin.work += '. ' + p.work; s.parts = s.parts.filter(x => x !== p); }
            else { p.in = to; p.fresh = false; }
            return `Part ${n} goes in /${to}.`;
          }
          if (what === 'here') s.parts = [{ in: own, work: 'All of it, in this feature' }];
          else s.made = true;
          s.phase = 'building'; next();
          return what === 'here' ? `${who()} does all of it in /${own}.` : others().length > 1 ? `${others().length} parts don't need each other, so they are built at the same time.` : 'On its way.';
        }, () => s.phase === 'plan' ? ['go', 'here', 'cancel', 'move 1 /Menu'] : s.phase === 'stopped' ? ['next'] : []],
        '/stop': ['Stops the parts being built', () => { if (s.phase !== 'building') throw 'Nothing is being built.'; halt(); for (const p of s.parts) if (p.state === 'working') p.state = undefined; s.phase = 'stopped'; return 'Stopped. What is recorded stays.'; }],
        '/done': ['Marks the task as done, and records it', () => {
          if (s.phase !== 'built') throw 'There is nothing to record yet.';
          mine().state = 'done'; s.phase = 'done';
          return `Recorded in /${own}.` + (others().length ? ` It builds on ${list(others().map(p => p.in))}, so a release takes those along.` : '');
        }],
      },
    };
  });

  // ---- Remember not Rediscover: the Changes blade ----
  const page = (...body) => ['<!doctype html>', '<html lang="en">', '<head>', '  <title>Mill Lane Bakery</title>', '  <link rel="stylesheet" href="css/site.css">', ...body[0], '</head>', '<body>', ...body[1], '  <h1>Welcome</h1>', '  <p>Fresh bread every morning.</p>', '  <p>Open seven days a week.</p>', '  <h2>Today</h2>', '  <ul>', '    <li>Sourdough</li>', '    <li>Rye</li>', '    <li>Pretzels</li>', '  </ul>', '  <footer>12 Mill Lane</footer>', ...body[2], '</body>', '</html>'];
  const sheet = '  <link rel="stylesheet" href="css/banner.css">', script = '  <script src="js/banner.js"></script>', close = ' <button>Close</button>';
  const banner = (text, more = '') => `  <div class="banner">${text}${more}</div>`;
  const tasks = {
    offer: { title: 'Run the offer at weekends too', day: '30 Dec, 16:05' }, close: { title: 'Let visitors close the banner', day: '30 Dec, 15:10' }, add: { title: 'Add a banner to the home page', day: '30 Dec, 14:24' },
  };
  const history = {
    'index.html': { about: 'The home page: a welcome, today’s breads and the address.', versions: [
      { task: 'offer', why: 'The bakery wants the half-price offer on Fridays and at weekends, so the banner’s text says so.', did: 'Change the banner’s text', text: page([sheet], [banner('Half price from Friday to Sunday', close)], [script]) },
      { task: 'close', why: 'Visitors who have read the offer can close it. The button is in the banner, and js/banner.js hides it.', did: 'Add a close button and its script', text: page([sheet], [banner('Half price on Fridays', close)], [script]) },
      { task: 'add', why: 'Added a gold banner above the heading, styled in css/banner.css.', did: 'Add the banner and its stylesheet', text: page([sheet], [banner('Half price on Fridays')], []) },
      { text: page([], [], []) }] },
    'js/banner.js': { about: 'Hides the banner when its button is pressed.', versions: [
      { task: 'close', why: 'The button in the banner needs a script. It only hides the banner on the page that is open.', did: 'Hide the banner on a click', text: ["const banner = document.querySelector('.banner');", "banner.querySelector('button').onclick = () => banner.remove();"] }] },
    'css/banner.css': { about: 'How the banner looks.', versions: [
      { task: 'close', why: 'Makes room for the close button at the right, without moving the text.', did: 'Put text and button on one line', text: ['.banner {', '  display: flex;', '  justify-content: space-between;', '  padding: 12px 20px;', '  background: gold;', '}'] },
      { task: 'add', why: 'Gold, as on the shop’s sign, and tall enough to be seen on a phone.', did: 'Style the banner', text: ['.banner {', '  padding: 12px 20px;', '  text-align: center;', '  background: gold;', '}'] }] },
  };
  /** The lines of two texts beside each other: [old number, old, new number, new], where a missing side is null. */
  const compare = (a, b) => {
    const same = Array.from({ length: a.length + 1 }, () => new Array(b.length + 1).fill(0)), rows = [];
    for (let i = a.length - 1; i >= 0; i--) for (let j = b.length - 1; j >= 0; j--) same[i][j] = a[i] === b[j] ? same[i + 1][j + 1] + 1 : Math.max(same[i + 1][j], same[i][j + 1]);
    let i = 0, j = 0, gone = [], came = [];
    const flush = () => { for (let k = 0; k < Math.max(gone.length, came.length); k++) rows.push([gone[k] ?? null, came[k] ?? null, true]); gone = []; came = []; };
    while (i < a.length || j < b.length) {
      if (i < a.length && j < b.length && a[i] === b[j]) { flush(); rows.push([i++, j++, false]); }
      else if (j >= b.length || i < a.length && same[i + 1][j] >= same[i][j + 1]) gone.push(i++);
      else came.push(j++);
    }
    flush();
    return rows;
  };
  /** A changed line with what is different in it marked. */
  const marked = (text, other) => {
    if (other === null) return esc(text);
    let from = 0, end = 0;
    while (from < Math.min(text.length, other.length) && text[from] === other[from]) from++;
    while (end < Math.min(text.length, other.length) - from && text.at(-1 - end) === other.at(-1 - end)) end++;
    return esc(text.slice(0, from)) + (from < text.length - end ? `<mark>${esc(text.slice(from, text.length - end))}</mark>` : '') + esc(text.slice(text.length - end));
  };
  play('remember', () => {
    let s;
    const files = () => Object.keys(history).filter(f => history[f].versions.some(v => v.task === s.task));
    const versions = () => history[s.file].versions, now = () => versions()[s.at], old = () => s.with ?? s.at + 1;
    const count = (a, b) => { const rows = compare(a, b).filter(r => r[2]); return `<em class="count"><span>+${rows.filter(r => r[1] !== null).length}</span> <span>−${rows.filter(r => r[0] !== null).length}</span></em>`; };
    const name = v => v.task ? tasks[v.task].title : 'The original file';
    const look = file => { s.file = file; s.at = Math.max(0, history[file].versions.findIndex(v => v.task === s.task)); s.with = null; s.shown = new Set(); };
    const diff = () => {
      const a = versions()[old()]?.text ?? [], b = now().text, rows = compare(a, b);
      const near = rows.map((_, i) => s.whole || rows.slice(Math.max(0, i - 2), i + 3).some(r => r[2]));
      const cell = (n, text, kind) => `<td class="n ${kind}">${n === null ? '' : n + 1}</td><td class="${kind}">${text}</td>`;
      let out = '', at = 0;
      while (at < rows.length) {
        let end = at;
        while (end < rows.length && !near[end]) end++;
        if (end > at && !s.shown.has(at)) { out += `<tr class="more"><td colspan="${s.inline ? 3 : 4}"><button type="button" data-fold="lines ${at}">⋯ Show ${many(end - at, 'unchanged line')}</button></td></tr>`; at = end; continue; }
        if (end === at) end++;
        for (; at < end; at++) {
          const [l, r, changed] = rows[at], mod = changed && l !== null && r !== null;
          if (!s.inline) out += `<tr>${cell(l, l === null ? '' : mod ? marked(a[l], b[r]) : esc(a[l]), !changed ? '' : mod ? 'mod' : l === null ? 'none' : 'del')}${cell(r, r === null ? '' : mod ? marked(b[r], a[l]) : esc(b[r]), !changed ? '' : mod ? 'mod' : r === null ? 'none' : 'add')}</tr>`;
          else if (!changed) out += `<tr><td class="n">${l + 1}</td><td class="n">${r + 1}</td><td>${esc(a[l])}</td></tr>`;
          else {
            let to = at; while (to < rows.length && rows[to][2]) to++;   // a run of changes: what went, then what came
            for (const [x, y] of rows.slice(at, to)) if (x !== null) out += `<tr><td class="n del">${x + 1}</td><td class="n del"></td><td class="del">${marked(a[x], y === null ? null : b[y])}</td></tr>`;
            for (const [x, y] of rows.slice(at, to)) if (y !== null) out += `<tr><td class="n add"></td><td class="n add">${y + 1}</td><td class="add">${marked(b[y], x === null ? null : a[x])}</td></tr>`;
            at = to - 1;
          }
        }
      }
      return `<div class="lines"><table class="${s.inline ? 'inline' : 'side'}">${s.inline ? '' : '<colgroup><col class="n"><col><col class="n"><col></colgroup>'}<tbody>${out}</tbody></table></div>`;
    };
    const card = (key, title, more, content) => `<div class="fc"><button type="button" class="fh" aria-expanded="${!s.closed.has(key)}" data-fold="card ${key}"><b>${title}</b><span>${more}</span>${chevron(!s.closed.has(key))}</button>${s.closed.has(key) ? '' : `<div class="fb">${content}</div>`}</div>`;
    return {
      hint: 'Pick a version to see what it changed and why, or compare it with any other.',
      start() { s = { task: 'close', whole: false, inline: innerWidth < 700, closed: new Set() }; look('index.html'); },
      view() {
        const v = now(), before = versions()[old()], mine = v.task === s.task;
        return `<div class="blades">${blade('changes', 'Changes', `Changed by ${tasks[s.task].title} · ${s.file}`, `<div class="split2">
          <div class="files"><b>Files</b>${files().map(f => { const h = history[f].versions, i = h.findIndex(x => x.task === s.task); return `<button type="button" class="file${f === s.file ? ' on' : ''}"${f === s.file ? ' aria-current="true"' : ''} data-run="/diff ${f}"><i class="${h[i + 1] ? 'M">M' : 'A">A'}</i> ${f} ${count(h[i + 1]?.text ?? [], h[i].text)}</button>`; }).join('')}</div>
          <div class="file-side">
            <div class="fc"><div class="hist"><div class="hh"><b>History</b><span>${many(versions().length, 'version')}, newest first</span>${v.task && !mine ? btn('Open task', `/version ${s.at + 1} open`, { tip: 'Go to the task that made this version' }) : ''}</div>
              <div role="radiogroup" aria-label="Versions">${versions().map((x, i) => `<button type="button" class="ver${i === s.at ? ' on' : ''}" role="radio" aria-checked="${i === s.at}" data-run="/version ${i + 1}"><i>${i === s.at ? '(•)' : '( )'}</i> <i class="${versions()[i + 1] ? 'M">M' : 'A">A'}</i> <span>${name(x)}</span>${x.task === s.task ? ' <small>this task</small>' : ''}</button>`).join('')}</div></div></div>
            ${card('diff', 'Diff', count(before?.text ?? [], v.text), `<div class="vb"><label>Compared with ${pick('/compare', [...versions().map((x, i) => [String(i + 1), i === s.at + 1 ? 'the version before it' : name(x)]).filter((_, i) => i !== s.at)], String(old() + 1), 'Compared with').replace('</select>', before ? '</select>' : '<option selected>nothing: the file was new</option></select>')}</label>
              <span role="radiogroup" aria-label="Columns">${radio(!s.inline, 'Side by side', '/diffview side')}${radio(s.inline, 'Inline', '/diffview inline')}</span><span role="radiogroup" aria-label="Lines">${radio(!s.whole, 'Changes', '/diffview changes')}${radio(s.whole, 'Whole file', '/diffview whole')}</span></div>${diff()}`)}
            ${card('why', 'Why it changed', v.task ? tasks[v.task].day : 'release r0', v.task ? `<h4>${name(v)}</h4><p>${v.why}</p><ul><li>${v.did}</li></ul><p class="meta">Recorded in /Banner by you, ${tasks[v.task].day}.</p>` : '<p>This is the file as it was when the project came into spaice.</p>')}
            ${card('about', 'About this file', s.file, `<p>${history[s.file].about}</p>`)}
          </div></div>`)}</div>`;
      },
      folded(what) { const [kind, key] = what.split(' '); folding(kind === 'card' ? s.closed : s.shown)(kind === 'card' ? key : +key); },
      commands: {
        '/version': ['Picks a version of the file: /version 2', to => {
          const [n, open] = to.split(/\s+/);
          if (!n) return versions().map((v, i) => `${i + 1}. ${name(v)}`).join('<br>');
          const v = versions()[+n - 1];
          if (!v) throw `There are ${versions().length} versions, and 1 is the newest.`;
          s.at = +n - 1; s.with = null; s.shown = new Set();
          if (open === 'open') { if (!v.task) throw 'No task made that version.'; s.task = v.task; return `This is “${name(v)}” now, with the files it changed.`; }
          return name(v) + '.';
        }, () => versions().map((_, i) => String(i + 1))],
        '/compare': ['Compares it with another version: /compare 3', to => {
          if (to === 'before') { s.with = null; s.shown = new Set(); return 'Compared with the version before it.'; }
          if (!versions()[+to - 1]) throw 'Say /compare before, or a version’s number.';
          if (+to - 1 === s.at) throw 'That is the version you are looking at.';
          s.with = +to - 1; s.shown = new Set();
          return `“${name(now())}” compared with “${name(versions()[s.with])}”.`;
        }, () => ['before', ...versions().map((_, i) => String(i + 1)).filter(n => +n - 1 !== s.at)]],
        '/diffview': ['How the diff looks: side, inline, changes or whole', to => {
          if (!['side', 'inline', 'changes', 'whole'].includes(to)) throw 'Say /diffview side, inline, changes or whole.';
          if (to === 'side' || to === 'inline') s.inline = to === 'inline'; else s.whole = to === 'whole';
          s.shown = new Set();
        }, () => ['side', 'inline', 'changes', 'whole']],
        '/diff': ['Opens one of the task’s files', to => { const f = files().find(x => x === to || last(x) === to); if (!f) throw `This task changed ${files().join(', ')}.`; look(f); return ''; }, () => files()],
        '/log': ['Lists the file’s versions', () => versions().map((v, i) => `${i + 1}. ${name(v)}`).join('<br>')],
        '/why': ['Says why the picked version changed', () => now().why ?? 'It is the original file.'],
      },
    };
  });

  // ---- Whole not Half: ticks, and what goes along with them ----
  play('whole', () => {
    let s, shut;
    const owner = owners(), below = f => all.filter(x => under(x, f));
    /** What the ticked features build on: the features they use and those above them, all the way. */
    const along = () => {
      const needs = new Set(), look = f => { for (const x of [...usedBy(f, owner), above(f)]) if (x && !needs.has(x)) { needs.add(x); look(x); } };
      s.ticked.forEach(look);
      return all.filter(f => needs.has(f) && !s.ticked.has(f));
    };
    const markOf = f => below(f).every(x => s.ticked.has(x)) ? 'x' : below(f).some(x => s.ticked.has(x)) || along().includes(f) ? '~' : ' ';
    const dep = f => {
      if (under(f, s.on)) return '';
      const mine = below(s.on), u = mine.some(m => usedBy(m, owner).some(x => under(x, f))), b = mine.some(m => usersOf(m, owner).some(x => under(x, f)));
      return u && b ? '⇅' : u ? '↗' : b ? '↙' : '';
    };
    const what = () => all.filter(f => s.ticked.has(f) || along().includes(f));
    const held = (base = s.base) => base ? all.filter(f => what().includes(f) || s.releases.find(r => r.name === base).has.includes(f)) : what();
    /** Features that could be in it and aren't: all they build on is. */
    const left = has => { const out = all.filter(f => { const on = [...usedBy(f, owner), above(f)].filter(Boolean); return on.length && !has.includes(f) && on.every(x => has.includes(x)); }); return out.length ? `Left out, though all ${out.length === 1 ? 'it builds' : 'they build'} on is in it: ${list(out)}.` : ''; };
    const problem = name => !name ? '' : /[^\w.-]/.test(name) ? 'Use letters, digits, - _ or .' : s.releases.some(r => r.name === name) ? `There is a release ${name} already.` : '';
    /** What a build was of. With anything else ticked or built on, it has to be built again. */
    const mix = base => held(base).join() + ' on ' + base;
    const build = () => `<div class="build">${s.built === mix(s.base) ? '<p class="meta">Built together: npm run build passes.</p>' : ''}<div class="bs">${btn(s.built === mix(s.base) ? 'Build again' : 'Build together', '/build' + (s.base ? ' on ' + s.base : ''))}</div></div>`;
    const ship = () => {
      if (!s.ticked.size) return '<div class="ship"><p class="meta">Tick a feature to publish or release it.</p></div>';
      const more = along(), files = 2 + held().flatMap(f => site.find(x => x.path === f).files).length;
      const top = `<p class="meta">${s.ticked.size} ticked${more.length ? ` · ${more.length} more they build on (half ticked): ${list(more)}` : ''}</p>`;
      if (s.asking) return `<div class="ship"><b>Publish features</b><p class="meta">${many(what().length, 'feature')} to GitHub, each as its own branch with the work recorded in it so far: ${list(what())}.</p><div class="bs">${btn('Publish', '/yes', { main: true })}${btn('Cancel', '/no')}</div></div>`;
      if (!s.naming) return `<div class="ship">${top}<div class="bs">${btn('Publish', '/publish')}${btn('Release…', '/release')}${btn('× Clear', '/untick all')}</div>${build()}</div>`;
      const bad = problem(s.name);
      return `<div class="ship">${top}<form><input type="text" data-input="name" aria-label="Release name" placeholder="Release name, for example v2" maxlength="24" autocomplete="off" spellcheck="false" value="${esc(s.name)}">
        <label class="put">Build on <select data-input="base" aria-label="Build on"><option value="">r0, the original code</option>${s.releases.map(r => `<option value="${esc(r.name)}"${r.name === s.base ? ' selected' : ''}>${esc(r.name)}</option>`).join('')}</select></label>
        ${s.base ? `<p class="meta">Keeps everything in ${esc(s.base)}, ticked or not: ${list(s.releases.find(r => r.name === s.base).has)}.</p>` : ''}
        <p class="meta${bad ? ' warn' : ''}">${bad || `${many(files, 'file')}, and it all fits together.`}</p>${!bad && left(held()) ? `<p class="meta">${left(held())}</p>` : ''}${build()}
        <input type="text" data-input="to" aria-label="Folder for releases" placeholder="Also into a folder (optional)" maxlength="60" autocomplete="off" spellcheck="false" value="${esc(s.to)}">
        <div class="bs">${btn('Release', `/release ${s.name}${s.base ? ' on ' + s.base : ''}${s.to ? ' to ' + s.to : ''}`, { main: true, off: !s.name || !!bad })}${btn('Cancel', '/no')}</div></form></div>`;
    };
    return {
      hint: 'Tick another feature, and see what comes along with it.',
      start() { shut = new Set(); s = { on: 'Components/Hero', ticked: new Set(['Components/Hero']), naming: false, asking: false, name: 'v2', base: '', to: '', built: '', releases: [{ name: 'v1', has: ['Banner'] }] }; },
      view: () => `<div class="blades">${blade('features', 'Features', 'In site', tree(all, shut, s.on, f => { const m = markOf(f); return { before: tick(m, (m === 'x' ? '/untick /' : '/tick /') + f, 'Tick ' + last(f)), right: dep(f) }; })
        + `<p class="legend">Links of ${last(s.on)}: ↗ depends on · ↙ depended on by · ⇅ both</p>${ship()}`)}</div>`,
      folded: path => folding(shut)(path),
      input(name, value) { s[name] = value.trim(); },
      commands: {
        '/cd': ['Goes to a feature: /cd /Menu', to => { s.on = find(to); return ''; }, () => all.map(f => '/' + f)],
        '/tick': ['Ticks a feature, with those under it: /tick /Menu', to => { const f = to ? find(to) : s.on; s.on = f; below(f).forEach(x => s.ticked.add(x)); s.asking = false; const more = along(); return more.length ? `${list(more)} ${more.length === 1 ? 'goes' : 'go'} with what you ticked.` : 'It needs nothing else.'; }, () => all.filter(f => markOf(f) !== 'x').map(f => '/' + f)],
        '/untick': ['Unticks one, or all', to => { if (to === 'all') s.ticked.clear(); else { const f = to ? find(to) : s.on; below(f).forEach(x => s.ticked.delete(x)); } s.asking = false; if (!s.ticked.size) s.naming = false; return ''; }, () => ['all', ...all.filter(f => s.ticked.has(f)).map(f => '/' + f)]],
        '/publish': ['Sends the ticked features to GitHub, after asking', () => { if (!s.ticked.size) throw 'Tick a feature first.'; s.asking = true; s.naming = false; return 'Nothing is sent until you say yes.'; }],
        '/yes': ['Answers yes', () => { if (!s.asking) throw 'Nothing was asked.'; s.asking = false; return `Published ${list(what())}, each on a branch of its own.`; }],
        '/no': ['Answers no', () => { s.asking = s.naming = false; return ''; }],
        '/build': ['Builds the ticked features together. Nothing is released', to => {
          if (!s.ticked.size) throw 'Tick a feature first.';
          const [on, base = ''] = to ? to.split(/\s+/) : [];
          if (on && (on !== 'on' || !s.releases.some(r => r.name === base))) throw 'Say what to build on, for example /build on v1.';
          s.built = mix(base);
          return `Built ${list(what())} together${base ? ' on ' + esc(base) : ''}: npm run build passes. Nothing is released.`;
        }],
        '/release': ['Releases the ticked features: /release v2', to => {
          if (!s.ticked.size) throw 'Tick a feature first.';
          s.asking = false;
          if (!to) { s.naming = true; return ''; }
          const [, first, folder] = to.match(/^(.*?)(?:\s+to\s+(.+))?$/), [name, on, base] = first.split(/\s+/), bad = problem(name);
          if (bad) throw bad;
          if (on && (on !== 'on' || !s.releases.some(r => r.name === base))) throw 'Say what it builds on, for example /release v2 on v1.';
          s.base = base ?? '';
          if (folder) s.to = folder === 'none' ? '' : folder;
          const has = held(); s.releases.push({ name, has }); s.naming = false; s.base = ''; s.name = 'v' + (s.releases.length + 1);
          return `Released ${esc(name)}: ${list(what())} on ${base ? `${esc(base)}, with everything ${esc(base)} has.` : 'the original code. Nothing else from earlier releases is in it.'}${s.to ? ` Its files are in the folder ${esc(name)} in ${esc(s.to)}.` : ''} ${left(has)}`.trim();
        }, () => ['v' + (s.releases.length + 1)]],
      },
    };
  });

  // ---- Structure not Sprawl: the features the agent proposes ----
  const structure = play('structure', ({ later, halt }) => {
    let s;
    const plans = [
      [['Banner', null, 'Offers above the home page.', 1], ['Home', null, 'A welcome, and today’s breads.', 2, ['Components/Button']], ['Menu', null, 'Breads and cakes, with prices.', 2], ['Contact', null, 'A form, opening hours and directions.', 2, ['Components/Button']], ['Components', null, 'Parts that the pages share.', 0], ['Button', 'Components', 'One look for every button.', 1], ['Image', 'Components', 'Photos that fit any screen.', 1]],
      [['Pages', null, 'What visitors can open.', 1], ['Home', 'Pages', 'A welcome, today’s breads and the offer.', 3, ['Shared']], ['Menu', 'Pages', 'Breads and cakes, with prices.', 2], ['Contact', 'Pages', 'A form, opening hours and directions.', 2, ['Shared']], ['Shared', null, 'Buttons, photos and the footer.', 2]],
    ];
    const pathOf = x => (x.up ? pathOf(at(x.up)) + '/' : '') + x.name, at = name => s.items.find(x => x.name === name);
    const inside = (x, top) => x === top || x.up && inside(at(x.up), top);
    const kids = up => s.items.filter(x => x.up === up);
    const known = typed => { const t = (typed ?? '').replace(/^\//, '').toLowerCase(); const x = s.items.find(i => pathOf(i).toLowerCase() === t) ?? s.items.find(i => i.name.toLowerCase() === t); if (!x) throw `There's no ${typed || 'feature of that name'} in the proposal.`; return x; };
    const suggest = () => { s.step = 'planning'; later(1300, () => { s.turn++; s.items = plans[s.turn % 2].map(([name, up, about, files, uses = []]) => ({ name, up, about, files, uses, keep: true })); s.step = 'review'; }); };
    const rows = (up, deep) => kids(up).map(x => `<div class="row plan${x.keep ? '' : ' dropped'}${x.name === s.on ? ' on' : ''}" style="--deep:${deep}" data-path="${x.name}">${tick(x.keep ? 'x' : ' ', `/project ${x.keep ? 'drop' : 'keep'} ${pathOf(x)}`, 'Keep ' + x.name)}<button type="button" class="name" data-fold="${x.name}"${x.name === s.on ? ' aria-current="true"' : ''} aria-describedby="how-to-move"><b>${x.name}</b><span>${x.about}</span><span>${[x.files ? many(x.files, 'file') : '', x.uses.length ? 'uses ' + x.uses.join(', ') : ''].filter(Boolean).join(' · ')}</span></button><i class="grip" aria-hidden="true">⠿</i></div>${rows(x.name, deep + 1)}`).join('');
    const reviewing = () => { if (s.step !== 'review') throw 'There is no proposal on screen.'; };
    return {
      hint: 'Untick a feature, or drag one onto another. Alt with the arrow keys moves the picked one.',
      start() { s = { turn: -1, on: null, items: [] }; s.items = plans[0].map(([name, up, about, files, uses = []]) => ({ name, up, about, files, uses, keep: true })); s.turn = 0; s.step = 'review'; },
      view() {
        const n = s.items.filter(x => x.keep).length;
        const inner = s.step === 'describe' ? `<p class="meta">Describe what the project is and what it should do. ${who()} reads the folder (changing nothing) and proposes its first features, for you to review.</p><b class="label">The project</b><p class="field">The website of a small bakery. A home page with a welcome and this week’s offer, a menu with prices, and a contact page with opening hours and directions.</p><div class="bs end">${btn('↵ Propose features', '/project suggest', { main: true })}</div>`
          : s.step === 'planning' ? `<p class="meta">${icon('working')} ${who()} is reading the folder…</p>`
          : s.step === 'made' ? `<p class="meta">Made with ${many(n, 'feature')}. Each starts with all the code there is, and main holds the releases.</p><div class="rows">${(function made(up, deep) { return kids(up).filter(x => x.keep).map(x => `<div class="row" style="--deep:${deep}"><span class="name">${x.name}</span><em>${x.about}</em></div>${made(x.name, deep + 1)}`).join(''); })(null, 0)}</div>`
          : `<p class="meta" id="how-to-move">${who()} proposes these features. Untick the ones you don't want (with what is under them). Drag one onto another to put it in there, or between two to change the order (Alt with the arrow keys does it too).</p><div class="rows drag">${rows(null, 0)}</div><div class="bs end">${btn('Back', '/project back')}${btn('↺ Suggest again', '/project suggest')}${btn(n ? `+ Create with ${many(n, 'feature')}` : 'Create without features', '/project create', { main: true })}</div>`;
        return `<div class="dialog"><b class="dt">${{ describe: 'Describe the project', planning: 'Describe the project', review: 'Proposed features', made: 'site' }[s.step]}</b>${inner}</div>`;
      },
      folded(name) { s.on = name; },
      commands: {
        '/project': ['Answers the proposal: drop, keep, move, suggest, create', to => {
          const [what, ...rest] = to.split(/\s+/);
          if (what === 'suggest') { if (s.step === 'planning') throw 'It is being worked out already.'; suggest(); return ''; }
          if (what === 'back') { halt(); s.step = 'describe'; return ''; }
          if (what === 'create') { reviewing(); s.step = 'made'; return ''; }
          if (what === 'keep' || what === 'drop') {
            reviewing();
            const x = known(rest[0]);
            if (what === 'drop') s.items.forEach(i => { if (inside(i, x)) i.keep = false; });
            else { for (let i = x; i; i = i.up && at(i.up)) i.keep = true; s.items.forEach(i => { if (inside(i, x)) i.keep = true; }); }
            return '';
          }
          if (what === 'move') {
            reviewing();
            const x = known(rest[0]), where = rest[1], target = rest[2] === 'main' ? null : known(rest[2]);
            if (!['under', 'before', 'after'].includes(where) || !target && where !== 'under') throw 'Say /project move <feature> <under | before | after> <feature>.';
            if (target && inside(target, x)) throw 'A feature can’t go inside itself.';
            s.items = s.items.filter(i => i !== x);
            if (where === 'under') { x.up = target?.name ?? null; s.items.push(x); }
            else { x.up = target.up; s.items.splice(s.items.indexOf(target) + (where === 'after' ? 1 : 0), 0, x); }
            s.on = x.name;
            return '';
          }
          throw 'Here: /project drop, keep, move, suggest, back or create.';
        }, () => s.step === 'review' ? ['suggest', 'create', 'back', 'move Banner under Home', 'drop Banner'] : ['suggest']],
      },
      /** What an arrow key with Alt does to the picked feature, as a command. */
      nudge(key) {
        const x = s.step === 'review' && s.on && at(s.on);
        if (!x) return null;
        const beside = kids(x.up), i = beside.indexOf(x);
        const [where, to] = { ArrowUp: ['before', beside[i - 1]], ArrowDown: ['after', beside[i + 1]], ArrowRight: ['under', beside[i - 1]], ArrowLeft: ['after', x.up && at(x.up)] }[key] ?? [];
        return to ? `/project move ${pathOf(x)} ${where} ${pathOf(to)}` : null;
      },
      nameOf: name => pathOf(at(name)), may: (what, target) => !inside(at(target), at(what)),
    };
  });

  if (structure) {
    const { stuff, click, part } = structure;
    stuff.addEventListener('keydown', e => {
      const command = e.altKey && part.nudge(e.key);
      if (!command) return;
      e.preventDefault(); click(command);
      $('.row.on .name', stuff)?.focus({ preventScroll: true });
    });
    // Dragging a row: onto another, or above or below it. A finger has to take the row by its grip, so that the page can still be scrolled.
    let held = null;
    const drop = () => { for (const r of stuff.querySelectorAll('.row')) r.classList.remove('before', 'after', 'under', 'held'); };
    stuff.addEventListener('pointerdown', e => {
      const row = e.target.closest('.drag .row');
      if (!row || e.button || e.target.closest('.tick') || e.pointerType !== 'mouse' && !e.target.closest('.grip')) return;
      held = { what: row.dataset.path, x: e.clientX, y: e.clientY, id: e.pointerId };
    });
    addEventListener('pointermove', e => {
      if (!held || e.pointerId !== held.id || !held.on && Math.hypot(e.clientX - held.x, e.clientY - held.y) < 6) return;
      held.on = true; drop(); held.to = null;
      $(`.row[data-path="${held.what}"]`, stuff)?.classList.add('held');
      const row = document.elementFromPoint(e.clientX, e.clientY)?.closest('.drag .row');
      if (!row || row.dataset.path === held.what || !part.may(held.what, row.dataset.path)) return;
      const { top, height } = row.getBoundingClientRect(), at = (e.clientY - top) / height;
      held.to = row.dataset.path; held.where = at < .28 ? 'before' : at > .72 ? 'after' : 'under';
      row.classList.add(held.where);
    });
    for (const end of ['pointerup', 'pointercancel']) addEventListener(end, e => {
      if (!held || e.pointerId !== held.id) return;
      const { on, what, where, to } = held; held = null; drop();
      if (!on) return;
      addEventListener('click', stop, { capture: true, once: true }); setTimeout(() => removeEventListener('click', stop, true));
      if (to && end === 'pointerup') click(`/project move ${part.nameOf(what)} ${where} ${part.nameOf(to)}`);
    });
    const stop = e => { e.stopPropagation(); e.preventDefault(); };
  }

  // ---- Mapped not Guessed: the files, and the lines between them ----
  const map = play('map', () => {
    let s;
    const order = ['Menu', 'Components/Hero', 'Contact', 'Components/Image', 'Components/Button', 'Banner'];
    const uses = () => usedBy(s.on, s.owner), users = () => usersOf(s.on, s.owner);
    return {
      hint: 'Pick a feature to follow its lines, or a file to put it somewhere else.',
      start() { s = { on: 'Components/Image', file: null, owner: owners() }; },
      view: () => `<div class="map"><svg aria-hidden="true"></svg>${order.map((f, i) => {
        const to = uses().includes(f), from = users().includes(f), files = Object.keys(s.owner).filter(x => s.owner[x] === f);
        return `<section class="bl${f === s.on ? ' on' : to ? ' to' : from ? ' from' : ''}${i > 2 ? ' low' : ''}"><button type="button" class="name" data-run="/cd /${f}" aria-pressed="${f === s.on}"><span>/${f.replace('/', '/<wbr>')}</span><em>${to && from ? '⇅' : to ? '↗' : from ? '↙' : ''}</em></button><div class="chips">${files.map(x => `<button type="button" class="chip${x === s.file ? ' on' : ''}" data-file="${x}" data-run="/diff ${x}">${last(x)}</button>`).join('') || '<span class="meta">no files</span>'}</div></section>`;
      }).join('')}</div>
      <div class="under">${s.file ? `<label class="put"><b>${s.file}</b> belongs to ${pick(`/assign ${s.file}`, order.map(f => ['/' + f, '/' + f]), '/' + s.owner[s.file], 'Belongs to')}</label>`
        : `<p>${uses().length ? `/${s.on} uses ${list(uses())}. ` : `/${s.on} uses no other feature. `}${users().length ? `Change it, and ${list(users()).replace(/, (?=[^,]*$)/, ' and ')} may be affected.` : 'Nothing else uses it.'}</p>`}
        <p class="legend">Links of ${last(s.on)}: <span class="lto">↗ depends on</span> · <span class="lfrom">↙ depended on by</span></p></div>`,
      // The lines only go down, up and across. Between two rows of cards each file that is used has a height of its own to go across at,
      // so that lines meet only where they lead to the same file.
      drawn(stuff) {
        const box = $('.map', stuff), svg = $('svg', box), o = box.getBoundingClientRect();
        const at = e => { const r = e.getBoundingClientRect(); return { left: r.left - o.left, right: r.right - o.left, top: r.top - o.top, bottom: r.bottom - o.top, mid: r.left + r.width / 2 - o.left }; };
        const cards = [...box.querySelectorAll('.bl')].map(e => ({ ...at(e), inside: [...e.querySelectorAll('.chip,.name span')].map(at) }));
        const rows = [...new Set(cards.map(c => Math.round(c.top)))].sort((x, y) => x - y).map(top => cards.filter(c => Math.abs(c.top - top) < 2));
        const chips = {};
        for (const e of box.querySelectorAll('.chip')) { const c = at(e), row = rows.findIndex(r => r[0].top < c.top && r[0].bottom > c.top); chips[e.dataset.file] = { ...c, row, card: rows[row].find(k => k.left < c.mid && k.right > c.mid) }; }
        // Out of a file, or into it: straight on, from the nearest place on its edge with nothing in the way, or else around from its side.
        const door = (c, x, down, toward) => {
          const others = c.card.inside.filter(k => k.left !== c.left || k.top !== c.top), y = down ? c.bottom : c.top, middle = (c.top + c.bottom) / 2;
          const ahead = others.filter(k => down ? k.top >= c.bottom - 1 : k.bottom <= c.top + 1), beside = others.filter(k => k.top < middle && k.bottom > middle);
          const free = at => at > c.card.left + 2 && at < c.card.right - 2 && !ahead.some(k => k.left < at + 2 && k.right > at - 2);
          const near = [x, c.left - 5, c.right + 5, ...ahead.flatMap(k => [k.left - 4, k.right + 4])].filter(free).sort((s, t) => Math.abs(s - x) - Math.abs(t - x));
          const edge = near.find(at => at > c.left + 5 && at < c.right - 5);
          if (edge !== undefined) return { x: edge, points: [[edge, y]] };
          const side = near.sort((s, t) => Math.abs(s - toward) - Math.abs(t - toward)).find(at => (at > c.right + 2 || at < c.left - 2) && !beside.some(k => at > c.mid ? k.left < at && k.left > c.mid : k.right > at && k.right < c.mid));
          return side === undefined ? { x, points: [[x, y]] } : { x: side, points: [[side > c.mid ? c.right : c.left, middle], [side, middle]] };
        };
        const drawnLinks = links.filter(([a, b]) => s.owner[a] !== s.owner[b]), across = [];
        const lines = drawnLinks.map(([a, b]) => {
          const p = chips[a], q = chips[b], down = p.row < q.row || p.row === q.row && p.row < rows.length - 1, into = p.row === q.row ? !down : down;
          const mates = drawnLinks.filter(l => l[0] === a).sort((x, y) => chips[x[1]].mid - chips[y[1]].mid), n = mates.findIndex(l => l[1] === b);
          let x = p.mid + (n - (mates.length - 1) / 2) * 14;
          if (Math.abs(p.row - q.row) === 1 && Math.abs(x - q.mid) < 14 && q.mid > p.left + 6 && q.mid < p.right - 6) x = q.mid;   // nearly under each other: one straight line
          const from = door(p, x, down, q.mid), to = door(q, q.mid, !into, p.mid), points = [...from.points];
          const cross = (gap, x1, x2) => { if (Math.abs(x1 - x2) < 1) return; const way = { gap, file: b, from: Math.min(x1, x2), to: Math.max(x1, x2) }; across.push(way); points.push([x1, way], [x2, way]); };
          const first = down ? p.row : p.row - 1, end = p.row === q.row ? first : down ? q.row - 1 : q.row;
          if (first === end) cross(first, from.x, to.x);
          else {   // past a whole row: beside its cards
            const passed = rows[down ? p.row + 1 : p.row - 1], beside = [...passed.slice(1).map((c, i) => (passed[i].right + c.left) / 2), passed[0].left - 4, passed.at(-1).right + 4];
            const lane = beside.sort((x, y) => Math.abs(x - from.x) + Math.abs(x - to.x) - Math.abs(y - from.x) - Math.abs(y - to.x))[0];
            cross(first, from.x, lane); cross(end, lane, to.x);
          }
          points.push(...to.points.reverse());
          return { kind: s.owner[a] === s.on ? 'to' : s.owner[b] === s.on ? 'from' : '', points };
        });
        rows.slice(1).forEach((row, gap) => {
          const here = across.filter(w => w.gap === gap), tracks = [];
          for (const file of new Set(here.map(w => w.file))) {
            const mine = here.filter(w => w.file === file), from = Math.min(...mine.map(w => w.from)) - 8, to = Math.max(...mine.map(w => w.to)) + 8;
            const track = tracks.find(t => t.every(u => u.to < from || u.from > to)) ?? tracks[tracks.push([]) - 1];
            track.push({ from, to, mine });
          }
          const top = rows[gap][0].bottom, height = row[0].top - top;
          tracks.forEach((t, i) => t.forEach(u => u.mine.forEach(w => { w.y = top + height * (i + 1) / (tracks.length + 1); })));
        });
        const square = points => {
          const all = points.map(([x, y]) => [x, y.gap === undefined ? y : y.y]).filter((p, i, l) => !i || Math.hypot(p[0] - l[i - 1][0], p[1] - l[i - 1][1]) > .5);
          return all.map((p, i) => {
            if (!i || i === all.length - 1) return `${i ? 'L' : 'M'}${p[0].toFixed(1)} ${p[1].toFixed(1)}`;
            const step = to => { const far = Math.hypot(to[0] - p[0], to[1] - p[1]), r = Math.min(5, far / 2) / far; return `${(p[0] + (to[0] - p[0]) * r).toFixed(1)} ${(p[1] + (to[1] - p[1]) * r).toFixed(1)}`; };
            return `L${step(all[i - 1])}Q${p[0].toFixed(1)} ${p[1].toFixed(1)} ${step(all[i + 1])}`;
          }).join('');
        };
        lines.sort((a, b) => a.kind.length - b.kind.length);
        svg.innerHTML = '<defs>' + ['', 'to', 'from'].map(k => `<marker id="tip${k}" class="${k}" viewBox="0 0 8 8" refX="7" refY="4" markerWidth="${k ? 5.5 : 7}" markerHeight="${k ? 5.5 : 7}" orient="auto"><path d="M1 1l6 3-6 3"/></marker>`).join('') + '</defs>' + lines.map(l => `<path class="${l.kind}" marker-end="url(#tip${l.kind})" d="${square(l.points)}"/>`).join('');
      },
      commands: {
        '/cd': ['Goes to a feature: /cd /Menu', to => { s.on = find(to, order); s.file = null; return ''; }, () => order.map(f => '/' + f)],
        '/diff': ['Picks a file: /diff js/menu.js', to => { const f = Object.keys(s.owner).find(x => x === to || last(x) === to); if (!f) throw 'Which file? For example /diff js/menu.js.'; s.file = f; s.on = s.owner[f]; return ''; }, () => Object.keys(s.owner)],
        '/assign': ['Says which feature a file belongs to: /assign js/map.js /Menu', to => {
          const [file, feature] = to.split(/\s+/), f = Object.keys(s.owner).find(x => x === file || last(x) === file);
          if (!f) throw 'Which file, and to which feature? For example /assign js/map.js /Menu.';
          s.owner[f] = find(feature ?? '', order); s.file = f; s.on = s.owner[f];
          return 'The links are worked out again.';
        }, () => ['js/map.js /Menu', 'js/prices.js /Contact']],
      },
    };
  });

  if (map) { new ResizeObserver(() => map.part.drawn(map.stuff)).observe(map.stuff); document.fonts?.ready.then(() => map.part.drawn(map.stuff)); }

  // ---- Permission not Forgiveness: the commands the agent may run ----
  play('permission', () => {
    let s;
    const known = {
      Node: { 'npm install': 'Install the packages in package.json, or add new ones. Package install scripts run with your permissions.', 'npm test': 'Run the package’s test script.', 'npm run build': 'Run the package’s build script.', 'npm run lint': 'Run the package’s lint script.' },
      Git: { 'git status': 'See which files changed. Read only.', 'git diff': 'See what changed in files. Read only.', 'git log': 'Read the commit history. Read only.' },
      '.NET': { 'dotnet build': 'Compile the solution to check that it builds.', 'dotnet test': 'Run the solution’s tests.', 'dotnet run': 'Run the app. It runs the solution’s own code, with your permissions.', 'dotnet restore': 'Download the NuGet packages the projects reference.', 'dotnet format': 'Reformat the code to the solution’s style rules. It edits files.' },
      Python: { pytest: 'Run the Python tests.', 'pip install': 'Install Python packages, downloading them. Install scripts run with your permissions.', python: 'Run Python scripts. Broad: it can run any code.' },
    };
    const prints = { 'npm test': '✔ prices add up\n✔ the menu shows every bread\n2 passed', 'npm run build': 'site built in dist/', 'npm run lint': 'no problems', 'git status': 'M js/menu.js', 'git diff': '+ gluten-free: true' };
    const every = Object.values(known).flatMap(g => Object.keys(g));
    return {
      hint: 'Tick what the agent may run, then try a command yourself.',
      start() { s = { may: ['npm test', 'git status'], shut: new Set(['Git', '.NET', 'Python']), tried: null }; },
      view: () => `<div class="dialog"><b class="dt">Project settings</b><div class="lh"><b class="label">Commands ${who()} may run</b><span class="chosen">Popular commands ${s.may.length}</span></div>
        <p class="field">${s.may.map(esc).join('<br>') || '<span class="meta">none yet</span>'}</p><p class="meta">${agents[agent].note}</p>
        <div class="rows cmds" data-scroll="cmds">${Object.entries(known).map(([group, its]) => {
          const names = Object.keys(its), on = names.filter(c => s.may.includes(c)).length, open = !s.shut.has(group);
          return `<div class="row"><button type="button" class="fold" aria-expanded="${open}" aria-label="${group}" data-fold="${group}">${chevron(open)}</button><button type="button" class="name" data-fold="${group}" tabindex="-1">${group}</button><em>${on}/${names.length}</em></div>` + (open ? names.map(c => { const has = s.may.includes(c); return `<div class="row plan" style="--deep:1">${tick(has ? 'x' : ' ', `/project ${has ? 'deny' : 'allow'} ${c}`, c)}<span class="name"><b>${c}</b><span>${its[c]}</span></span></div>`; }).join('') : '');
        }).join('')}</div></div>
        <div class="try"><b class="label">Try one in the chat</b><div class="bs">${['!npm test', '!npm run build', '!npm run deploy', '!npm test & git push'].map(c => btn(esc(c), c)).join('')}</div>${s.tried ? `<pre class="${s.tried.ok ? '' : 'bad'}">${esc(s.tried.text)}</pre>` : ''}</div>`,
      folded: group => folding(s.shut)(group),
      commands: {
        '/project': ['Says what the agent may run: allow npm run build, deny npm test', to => {
          const [what, ...rest] = to.split(/\s+/), c = rest.join(' ');
          if (what !== 'allow' && what !== 'deny' || !c) throw 'Say /project allow <command> or /project deny <command>.';
          if (c.length > 60) throw 'That is a long one. Try a shorter command.';
          s.may = s.may.filter(x => x !== c); if (what === 'allow') s.may.push(c);
          return `The agent may ${what === 'allow' ? 'run ' + esc(c) + ' now' : 'no longer run ' + esc(c)}.`;
        }, () => [...every.filter(c => !s.may.includes(c)).map(c => 'allow ' + c), ...s.may.map(c => 'deny ' + c)]],
        '!': ['Runs one of the allowed commands: !npm test', line => {
          const no = why => { s.tried = { text: why }; throw why; }, may = s.may.join(', ') || 'none yet; add them in the project’s settings';
          if (!line) return 'Allowed here: ' + esc(may);
          if (/[&|;<>^%$`]/.test(line)) no('One plain command only: no & | ; < > ^ % $ ` or line breaks.');
          const by = s.may.find(c => line === c || line.startsWith(c + ' '));
          if (!by) no(`“${line}” isn't one of the project's allowed commands (${may}).`);
          s.tried = { ok: true, text: `$ ${line}\n${prints[by] ?? 'done'}` };
          return 'Allowed. (Nothing really runs on this page.)';
        }],
      },
    };
  });

  // ---- Choice not Lock-in: the project's agent ----
  play('choice', () => {
    let s;
    const waiting = ['Let visitors close the banner', 'Show prices with tax', 'Add directions from the station', 'Use a wider photo in the hero'];
    const mine = () => s.kept[agent] ??= {};
    const set = (what, value, known) => { const v = !value || value === 'default' ? undefined : value; if (v && known && !known.includes(v)) throw known.length ? `${who()} knows ${known.join(', ')}.` : `${who()} takes no effort: only default.`; mine()[what] = v; };
    return {
      hint: 'Change the agent, then add a task. The ones already there keep theirs.',
      start() { agent = 'claude'; s = { kept: {}, other: false, tasks: [{ title: 'Add a banner to the home page', by: 'claude', done: true }, { title: waiting[0], by: 'claude' }], next: 1 }; others(); },
      view() {
        const a = agents[agent], { model, effort } = mine(), models = [...a.models, ...(model && !a.models.includes(model) ? [model] : [])];
        return `<div class="dialog"><b class="dt">Project settings</b><div class="three">
          <label><b class="label">Coding agent</b>${pick('/project agent', Object.entries(agents).map(([id, x]) => [id, x.name]), agent, 'Coding agent')}</label>
          <label><b class="label">Model</b>${pick('/project model', [['default', 'Its default'], ...models.map(m => [m, m]), ['…', 'Other…']], s.other ? '…' : model ?? 'default', 'Model')}</label>
          <label><b class="label">Effort</b>${pick('/project effort', [['default', 'Its default'], ...a.efforts.map(m => [m, m])], effort ?? 'default', 'Effort')}</label></div>
          ${s.other ? `<form class="other"><input type="text" data-input="model" aria-label="Model name" maxlength="40" autocomplete="off" spellcheck="false" placeholder="The model’s name, as ${a.server ?? a.name} calls it" value="${esc(s.typed ?? '')}">${btn('Use it', '/project model ' + (s.typed ?? ''), { main: true, off: !s.typed })}</form>` : ''}</div>
          ${blade('tasks', 'Tasks', 'In Banner', `<div class="rows">${s.tasks.map(t => `<div class="task"><span class="tick ${t.done ? 'on' : ''}">[<i>${t.done ? '✔' : ' '}</i>]</span><span><b class="${t.done ? 'over' : ''}">${t.title}</b><small>${t.done ? 'recorded' : 'started'} · ${agents[t.by].name}${t.how ? ' · ' + esc(t.how) : ''}</small></span></div>`).join('')}</div>`, btn('+ Task', '/new', { off: s.next >= waiting.length, tip: 'Start the next task' }))}`;
      },
      input(_, value) { s.typed = value.trim(); },
      commands: {
        '/project': ['Chooses the agent, its model or its effort: /project agent codex', to => {
          const [what, ...rest] = to.split(/\s+/), value = rest.join(' ');
          if (what === 'agent') {
            const id = Object.keys(agents).find(k => k === value.toLowerCase() || agents[k].name.toLowerCase() === value.toLowerCase());
            if (!id) throw 'There are claude, codex, antigravity and local.';
            agent = id; s.other = false; others();
            const { model, effort } = mine();
            return `New tasks go to ${agents[agent].text ?? who()}${model || effort ? ', with ' + [model, effort].filter(Boolean).map(esc).join(' and ') + ' as you had it' : ''}. Everything recorded so far stays.`;
          }
          if (what === 'model') { s.other = value === '…'; if (s.other) { s.typed = ''; return ''; } set('model', value); const runs = agents[agent].server; return value === 'default' ? (runs ? `${runs} uses the model that is loaded.` : `${who()} chooses its model.`) : `${runs ? runs + ' runs' : who() + ' uses'} ${esc(value)}.`; }
          if (what === 'effort') { set('effort', value, agents[agent].efforts); return ''; }
          throw 'Say /project agent, /project model or /project effort.';
        }, () => [...Object.keys(agents).map(a => 'agent ' + a), ...agents[agent].models.map(m => 'model ' + m), ...agents[agent].efforts.map(m => 'effort ' + m)]],
        '/new': ['Starts the next task', () => {
          if (s.next >= waiting.length) throw 'That is enough for one bakery.';
          const { model, effort } = mine();
          s.tasks.push({ title: waiting[s.next++], by: agent, how: [model, effort].filter(Boolean).join(', ') });
          return `${who()} has it.`;
        }],
      },
    };
  });
  /** The agent was changed: the pieces that name it are drawn again. */
  function others() { for (const id of ['reuse', 'structure', 'permission', 'agents']) redraw[id]?.(); }

  // ---- Overlap not Overwrite: several agents ----
  play('agents', ({ later }) => {
    let s, shut;
    const queue = [['Contact', 'Add directions from the station', 'js/map.js'], ['Components/Hero', 'Use a wider photo in the hero', 'js/hero.js'], ['Menu', 'Add a gluten-free list', 'js/menu.js'], ['Components/Button', 'Round the corners of the buttons', 'js/button.js'], ['Contact', 'Show today’s opening hours', 'js/contact.js'], ['Banner', 'Hide the banner on Mondays', 'js/banner.js']];
    const open = () => s.jobs.filter(j => j.state !== 'recorded'), job = n => s.jobs.find(j => j.n === n);
    const clash = j => j.state !== 'waiting' && open().find(o => o !== j && o.file === j.file && o.state !== 'waiting');
    const fill = () => {
      for (const j of s.jobs) {
        if (open().filter(x => x.state === 'working').length >= s.most) return;
        if (j.state === 'waiting') begin(j);
      }
    };
    const begin = j => { j.state = 'working'; const run = j.run = {}; later(5200 + 1700 * (j.n % 3), () => { if (j.state !== 'working' || j.run !== run) return; j.state = 'you'; fill(); }); };
    const add = (title, feature, file) => { const j = { n: ++s.last, title, in: feature, file, state: 'waiting', by: who() }; s.jobs.push(j); s.wake?.(); s.on = feature; fill(); return j.state === 'working' ? `${j.by} has it, in its own copy of the files.` : `It waits: ${many(s.most, 'agent')} may work at once.`; };
    const need = n => { const j = job(+n); if (!j || j.state === 'recorded') throw open().length ? `Which one? ${open().map(x => x.n).join(', ')}.` : 'Nothing is going on.'; return j; };
    const row = j => { const o = clash(j); return `<div class="job"><button type="button" class="goto" data-run="/jobs ${j.n}">[${j.n}] ${esc(j.title)}</button><p class="meta">${{ working: j.settles ? 'putting two versions together' : 'working', waiting: 'waiting for its turn', you: 'edits not recorded yet' }[j.state]} · /${j.in} · ${j.by}</p>${o ? `<p class="meta warn">“${esc(o.title)}” changes the same places in ${j.file}</p>` : ''}<div class="bs">${j.state === 'you' ? btn('✔ Done', `/jobs ${j.n}; /done`, { tip: 'Record what it changed' }) : btn('× Stop', '/stop ' + j.n)}</div></div>`; };
    return {
      hint: 'Send the next request without waiting for the first. In this section you can also type your own at the bottom of the page.',
      start() {
        shut = new Set();
        s = { most: 3, last: 3, next: 0, on: 'Banner', picked: 3, jobs: [
          { n: 1, title: 'Show prices with tax', in: 'Menu', file: 'js/prices.js', state: 'working', by: who() },
          { n: 2, title: 'Make the banner blue', in: 'Banner', file: 'css/banner.css', state: 'working', by: who() },
          { n: 3, title: 'Match the banner to the logo', in: 'Banner', file: 'css/banner.css', state: 'you', by: who() }] };
        s.wake = () => { s.wake = null; s.jobs.filter(j => j.state === 'working').forEach(begin); };   // they stand still until someone plays
      },
      view() {
        const groups = [['working', 'At work'], ['waiting', 'Waiting'], ['you', 'For you']].map(([k, t]) => [k, t, open().filter(j => j.state === k)]).filter(g => g[2].length), next = queue[s.next % queue.length];
        const here = s.jobs.filter(j => under(j.in, s.on));
        return `<div class="topbar"><b>spaice.dev</b>${groups.map(([k, , js]) => `<span>${icon(k)} ${js.length} ${{ working: 'working', waiting: 'waiting', you: 'for you' }[k]}</span>`).join('')}${open().some(clash) ? `<span class="warn">${icon('clash')} same places</span>` : ''}</div>
          <div class="blades three-up">${blade('features', 'Features', 'In site', tree(all, shut, s.on, f => {
            const js = open().filter(j => shut.has(f) ? under(j.in, f) : j.in === f), kinds = ['working', 'waiting', 'you'].map(k => [k, js.filter(j => j.state === k).length]).filter(k => k[1]);
            return { after: kinds.map(([k, n]) => icon(k) + (n > 1 ? `<small>${n}</small>` : '')).join('') + (js.some(clash) ? icon('clash') : ''), right: s.jobs.filter(j => under(j.in, f)).length || '' };
          }))}
          ${blade('tasks', 'Tasks', 'In ' + last(s.on), `<div class="rows">${here.map(j => `<div class="task${j.n === s.picked ? ' on' : ''}"><button type="button" class="tick ${j.state === 'recorded' ? 'on' : ''}" role="checkbox" aria-checked="${j.state === 'recorded'}" aria-label="Done: ${esc(j.title)}" data-run="/jobs ${j.n}; /done"${j.state === 'you' ? '' : ' disabled'}>[<i>${j.state === 'recorded' ? '✔' : ' '}</i>]</button><span><b class="${j.state === 'recorded' ? 'over' : ''}">${esc(j.title)}</b><small>${{ recorded: 'recorded', waiting: 'waits for its turn', you: 'edits not recorded yet', working: j.by + ' is working' }[j.state]}</small></span></div>`).join('') || '<p class="meta pad">No tasks here yet.</p>'}</div>`)}
          ${blade('jobs', 'Work', '', `<div class="list" data-scroll="jobs">${groups.map(([k, t, js]) => `<h4>${icon(k)} ${t}</h4>${js.map(row).join('')}`).join('') || '<p class="meta pad">Nothing is going on, and nothing waits for you.</p>'}</div>`)}</div>
          <div class="ask"><span class="at">site:/${next[0]} ›</span><span class="req">${next[1]}</span>${btn('Send ↵', '/send', { main: true })}<span class="most">Agents at once ${btn('−', '/jobs most ' + (s.most - 1), { off: s.most < 2, tip: 'One fewer' })}<b>${s.most}</b>${btn('+', '/jobs most ' + (s.most + 1), { off: s.most > 5, tip: 'One more' })}</span></div>`;
      },
      folded: path => folding(shut)(path),
      plain: text => { if (text.length > 80) throw 'Say it in a few words here.'; return add(text, s.on, `js/new-${s.last + 1}.js`); },
      commands: {
        '/jobs': ['Goes to one, or says how many work at once: /jobs most 5', to => {
          const [what, n] = to.split(/\s+/);
          if (!what) return open().map(j => `[${j.n}] ${esc(j.title)}`).join('<br>') || 'Nothing is going on.';
          if (what === 'most') { if (!(+n >= 1 && +n <= 6)) throw 'From 1 to 6 on this page.'; s.most = +n; s.wake?.(); fill(); return `${many(s.most, 'agent')} may work at once.`; }
          const j = need(what); s.on = j.in; s.picked = j.n; return '';
        }, () => [...open().map(j => String(j.n)), 'most 5']],
        '/send': ['Sends the next request', () => { const [f, t, file] = queue[s.next++ % queue.length]; return add(t, f, file); }],
        '/stop': ['Stops one: /stop 2', n => { const j = need(n); if (j.state === 'you') throw 'It has finished.'; s.wake?.(); s.jobs = s.jobs.filter(x => x !== j); fill(); return `Stopped “${esc(j.title)}”.`; }, () => open().filter(j => j.state !== 'you').map(j => String(j.n))],
        '/done': ['Records the task you are in', () => {
          const j = job(s.picked);
          if (!j || j.state !== 'you') throw 'Go to a task that has finished first, for example with /jobs 3.';
          s.wake?.();
          const first = s.jobs.find(o => o !== j && o.state === 'recorded' && o.file === j.file && !j.settles);
          if (first) { j.settles = true; begin(j); return `Not recorded yet: “${esc(first.title)}” changed the same places. ${j.by} is putting the two together.`; }
          j.state = 'recorded';
          return `Recorded in /${j.in}.`;
        }],
        '/cd': ['Goes to a feature: /cd /Menu', to => { s.on = find(to); return ''; }, () => all.map(f => '/' + f)],
      },
    };
  });

  // ---- Pick not Merge: three features, and the releases made of them ----
  // Both drawings have the same rows: main, then a line for each feature. The left one stands still.
  // They are drawn for 330 across. Where there is less room, everything moves closer (x) but keeps its size.
  let room = 1;
  const x = at => Math.round(at * room * 10) / 10;
  const lane = 44, dot = (at, y, kind = '') => `<circle class="${kind}" cx="${x(at)}" cy="${y}" r="5.5"/>`, y = row => lane / 2 + row * lane;
  const tag = (at, y, text, kind = '') => `<g class="tag ${kind}"><rect x="${x(at) - (room < .6 ? 12.5 : 17)}" y="${y - 12}" width="${room < .6 ? 25 : 34}" height="24" rx="4"/><text x="${x(at)}" y="${y + 4.5}">${esc(text)}</text></g>`;
  const graph = (rows, inner, label) => `<svg viewBox="0 0 ${x(330)} ${rows * lane}" role="img" aria-label="${esc(label)}">${inner}</svg>`;
  const merged = $('#releases .merged');
  const drawMerged = () => {
    const into = (row, from, at, kind = '') => `<path class="line ${kind}" d="M${x(from)} ${y(1)}V${y(row) - 8}q0 8 8 8H${x(at) - 8}q8 0 8 -8V${y(1)}"/>`;
    merged.innerHTML = `<div class="lanes"><div class="labels"><span>main</span><span>develop</span><span>Banner</span><span>Menu</span><span class="amber">Contact</span></div>${graph(5,
      `<path class="line main" d="M${x(20)} ${y(0)}H${x(322)}"/><path class="line dev" d="M${x(34)} ${y(0)}V${y(1) - 8}q0 8 8 8H${x(278) - 8}q8 0 8 -8V${y(0)}"/>${into(2, 60, 130)}${into(3, 92, 184)}${into(4, 120, 236, 'half')}
      ${dot(84, y(2))}${dot(108, y(2))}${dot(122, y(3))}${dot(154, y(3))}${dot(156, y(4), 'half')}${dot(190, y(4), 'half')}${dot(130, y(1), 'dev')}${dot(184, y(1), 'dev')}${dot(236, y(1), 'dev')}${tag(34, y(0), 'v1')}${tag(278, y(0), 'v2', 'new')}`,
      'Banner, Menu and Contact each branch from develop and merge back into it. Release v2 merges develop into main, so it has all three, and Contact is only half done.')}</div>
      <p class="holds"><b>v2</b> holds Banner, Menu and <span class="amber">half of Contact</span></p>`;
  };
  play('releases', () => {
    let s;
    const names = ['Banner', 'Menu', 'Contact'], notes = { v2: 'Menu turns out to have a bug: untick it, and the next release goes without.' };
    const next = () => 'v' + (s.releases.length + 2), at = i => 150 + 62 * i;
    return {
      hint: 'Tick what is ready, and release it.',
      start() { s = { ticked: new Set(['Banner', 'Menu']), releases: [], done: false }; },
      view() {
        const full = s.releases.length > 2, coming = !full && s.ticked.size ? [{ name: next(), has: [...s.ticked], coming: true }] : [];
        const all = [...s.releases, ...coming];
        const wires = all.map((r, i) => r.has.map(f => { const row = names.indexOf(f) + 1; return `<path class="line up${r.coming ? ' coming' : ''}" d="M${x(at(i) - 22)} ${y(row)}q${x(22)} 0 ${x(22)} -10V${y(0) + 12}"/>${dot(at(i) - 22, y(row), 'join')}`; }).join('')).join('');
        const lanes = names.map((f, i) => { const half = f === 'Contact' && !s.done; return `<path class="line ${half ? 'half' : ''}" d="M${x(34)} ${y(0)}V${y(i + 1) - 8}q0 8 8 8H${x(322)}"/>${dot(66, y(i + 1), half ? 'half' : '')}${dot(96, y(i + 1), half ? 'half' : '')}`; }).join('');
        const latest = s.releases.at(-1);
        return `<div class="lanes"><div class="labels"><span>main</span>${names.map(f => { const has = s.ticked.has(f), half = f === 'Contact' && !s.done; return `<span class="${half ? 'amber' : ''}">${tick(has ? 'x' : ' ', (has ? '/untick /' : '/tick /') + f, 'Tick ' + f)}<button type="button" class="name" data-run="${(has ? '/untick /' : '/tick /') + f}" tabindex="-1">${f}</button></span>`; }).join('')}</div>${graph(4,
          `<path class="line main" d="M${x(20)} ${y(0)}H${x(322)}"/>${lanes}${wires}${tag(34, y(0), 'r0')}${all.map((r, i) => tag(at(i), y(0), r.name, r.coming ? 'coming' : 'new')).join('')}`,
          `Banner, Menu and Contact each keep a line of their own. ${s.releases.map(r => `${r.name} holds ${r.has.join(' and ')}`).join('. ')}`)}</div>
          <p class="holds">${latest ? `<b>${latest.name}</b> holds ${latest.has.join(', ')}, and nothing else.` : `<b>${coming.length ? next() : 'A release'}</b> will hold ${s.ticked.size ? [...s.ticked].join(', ') : 'what you tick'}.`}${!s.done && !s.ticked.has('Contact') ? ' <span class="amber">Contact is half done, and stays out.</span>' : !s.done ? ' <span class="amber">Contact is only half done.</span>' : ''}</p>
          <div class="bs">${btn(full ? 'Release' : `Release ${next()}`, '/release ' + next(), { main: true, off: full || !s.ticked.size })}${s.done ? '' : btn('✔ Finish Contact', '/done')}</div>`;
      },
      commands: {
        '/tick': ['Ticks a feature: /tick /Contact', to => { s.ticked = new Set(names.filter(f => s.ticked.has(f) || f === find(to, names))); return ''; }, () => names.filter(f => !s.ticked.has(f)).map(f => '/' + f)],
        '/untick': ['Unticks one', to => { s.ticked.delete(find(to, names)); return ''; }, () => [...s.ticked].map(f => '/' + f)],
        '/done': ['Finishes Contact', () => { if (s.done) throw 'It is done.'; s.done = true; return 'Contact is finished. It goes into the next release you tick it for.'; }],
        '/release': ['Releases what is ticked: /release v2', () => {
          if (!s.ticked.size) throw 'Tick a feature first.';
          if (s.releases.length > 2) throw 'That is all this drawing has room for. Start over to try again.';
          const name = next(); s.releases.push({ name, has: [...s.ticked] });
          return `Released ${name}. ${notes[name] ?? ''}`;
        }],
      },
    };
  });
  if (merged) {
    drawMerged();
    new ResizeObserver(() => {
      const width = $('.lanes svg', merged).getBoundingClientRect().width, now = Math.min(1, width / 330);
      if (!width || Math.abs(now - room) < .01) return;
      room = now; drawMerged(); redraw.releases?.();
    }).observe(merged);
  }
})();
