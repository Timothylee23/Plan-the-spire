// Reads decompiled game source and writes src/Data/effects.json: what each card, potion does when used.
// Usage: node tools/gen-effects.js <folder with decompiled sts2.dll>
// Only facts are stored (which effect, which named variable holds the amount). Live numbers come from the game.
const fs = require('fs'), path = require('path');
const root = process.argv[2];
if (!root) { console.error('usage: node tools/gen-effects.js <decompiled sts2 folder>'); process.exit(1); }
const out = path.join(__dirname, '..', 'src', 'Data', 'effects.json');

// Body of the method whose signature matches `re`, braces included.
function body(src, re) {
  const m = re.exec(src); if (!m) return '';
  let i = src.indexOf('{', m.index + m[0].length - 1), depth = 0;
  const arrow = src.indexOf('=>', m.index + m[0].length - 1);
  if (i < 0 || (arrow >= 0 && arrow < i)) return src.slice(m.index, src.indexOf(';', m.index));
  for (let j = i; j < src.length; j++) {
    if (src[j] === '{') depth++;
    else if (src[j] === '}' && --depth === 0) return src.slice(i, j + 1);
  }
  return '';
}

// Arguments of the call whose "(" is at `open`.
function args(s, open) {
  const list = []; let depth = 0, start = open + 1;
  for (let j = open; j < s.length; j++) {
    const c = s[j];
    if ('([{'.includes(c)) depth++;
    else if (')]}'.includes(c)) { if (--depth === 0) { list.push(s.slice(start, j).trim()); return { list, end: j }; } }
    else if (c === ',' && depth === 1) { list.push(s.slice(start, j).trim()); start = j + 1; }
  }
  return { list, end: s.length };
}

const ALIAS = { Vulnerable: 'VulnerablePower', Weak: 'WeakPower', Strength: 'StrengthPower', Dexterity: 'DexterityPower', Poison: 'PoisonPower', Doom: 'DoomPower' };
// An amount: {v:"VarName"}, {n:3}, or {x:1} when it can't be read statically.
function amount(e, locals) {
  if (e === undefined) return { n: 1 };
  e = e.trim();
  let m;
  if ((m = /^-?\(?-?(\d+)m?\)?$/.exec(e))) return { n: e.startsWith('-') ? -m[1] : +m[1] };
  e = e.replace(/\.(?:BaseValue|IntValue|PreviewValue)$/, (s, i) => /DynamicVars/.test(e) ? s : "");
  const neg = /^-/.test(e);
  if ((m = /DynamicVars(?:\.(\w+)|\["(\w+)"\])/.exec(e))) {
    const v = m[2] || ALIAS[m[1]] || m[1];
    return neg ? { v, neg: 1 } : { v };
  }
  if (/ResolveEnergyXValue/.test(e)) return { v: '#X' };
  if (locals[e] !== undefined && locals[e] !== e) { const l = locals[e]; delete locals[e]; const r = amount(l, locals); locals[e] = l; return r; }
  return { x: 1 };
}
// Nesting depth of conditionals/loops around position i.
function context(s, i) {
  const stack = []; let cond = 0, loop = null;
  const re = /\b(if|else|for|foreach|while|switch)\b|[{}]/g; let m, pending = null;
  while ((m = re.exec(s)) && m.index < i) {
    if (m[0] === '{') { stack.push(pending); pending = null; }
    else if (m[0] === '}') stack.pop();
    else {
      let head = '';
      if (m[0] !== 'else') { const o = s.indexOf('(', m.index); const a = args(s, o); head = s.slice(o + 1, a.end); re.lastIndex = a.end; if (a.end > i) break; }
      pending = { k: m[0], head };
    }
  }
  for (const c of stack) { if (!c) continue; if (/if|else|switch/.test(c.k)) cond++; else loop = c.head; }
  return { cond, loop };
}

function parse(src, method) {
  const b = body(src, method); if (!b) return null;
  const locals = {};
  for (const m of b.matchAll(/\b(?:int|decimal|var|\w+Var)\s+(\w+)\s*=\s*([^;]+);/g)) locals[m[1]] = m[2];
  const ops = [];
  const add = (i, op) => {
    const c = context(b, i);
    if (c.cond) op.cond = 1;
    if (c.loop !== null) {
      const m = /<\s*([^;]+);/.exec(c.loop);
      if (m) op.times = amount(m[1], locals); else op.each = 1;
    }
    ops.push(op);
  };
  const who = e => /\.Target\b|\btarget\b/.test(e) ? 'target' : /HittableEnemies|Enemies|\benemy\b|\bitem\w*\b|Opponents/.test(e) ? 'enemies' : /Owner/.test(e) ? 'self' : 'other';
  for (const m of b.matchAll(/\b(\w+Cmd)\.(\w+)(?:<(\w+)>)?\s*\(/g)) {
    const a = args(b, m.index + m[0].length - 1), k = m[1] + '.' + m[2], i = m.index, A = a.list;
    if (k === 'DamageCmd.Attack') {
      const chain = b.slice(a.end, (() => { const e = b.indexOf(';', a.end); return e < 0 ? b.length : e; })());
      const hc = /WithHitCount\(/.exec(chain);
      const op = { op: 'dmg', ...(/FromOsty/.test(chain) ? { osty: 1 } : {}), amt: amount(A[0], locals), to: /TargetingAllOpponents/.test(chain) ? 'enemies' : /Random/.test(chain) ? 'random' : 'target' };
      if (hc) op.hits = amount(args(chain, hc.index + hc[0].length - 1).list[0], locals);
      add(i, op);
    } else if (k === 'CreatureCmd.Damage') {
      const t = A[1] || "";
      add(i, { op: who(t) === 'self' ? 'hploss' : 'dmg', amt: amount(A.find(x => /DynamicVars|^\d+m?$/.test(x)) || A[2], locals), to: who(t), raw: 1 });
    } else if (k === 'CreatureCmd.GainBlock') add(i, { op: 'block', amt: amount(A[1], locals) });
    else if (k === 'PowerCmd.Apply' && m[3]) add(i, { op: 'power', p: m[3], to: who(A[1] || ''), amt: amount(A[2], locals) });
    else if (k === 'CardPileCmd.Draw' || k === 'CardPileCmd.DrawWithoutBlockingOnOtherPlayers') add(i, { op: 'draw', amt: A.length < 3 ? { n: 1 } : amount(A[1], locals) });
    else if (k === 'PlayerCmd.GainEnergy') add(i, { op: 'energy', amt: amount(A[0], locals) });
    else if (k === 'PlayerCmd.LoseEnergy') add(i, { op: 'energy', amt: { n: -1 } });
    else if (k === 'PlayerCmd.GainStars') add(i, { op: 'stars', amt: amount(A[0], locals) });
    else if (k === 'PlayerCmd.GainGold') add(i, { op: 'gold', amt: amount(A[0], locals) });
    else if (k === 'PlayerCmd.EndTurn') add(i, { op: 'endturn' });
    else if (k === 'OrbCmd.Channel') add(i, { op: 'orb', p: m[3] || 'Random', amt: { n: 1 } });
    else if (k === 'OrbCmd.EvokeNext') add(i, { op: 'evoke', amt: { n: 1 } });
    else if (k === 'OrbCmd.AddSlots') add(i, { op: 'orbslot', amt: amount(A[1], locals) });
    else if (k === 'OstyCmd.Summon') add(i, { op: 'summon', amt: amount(A.find(x => /DynamicVars|^\d+m?$/.test(x)), locals) });
    else if (k === 'ForgeCmd.Forge') add(i, { op: 'forge', amt: amount(A[0], locals) });
    else if (k === 'CreatureCmd.Heal') add(i, { op: 'heal', amt: amount(A[1], locals) });
    else if (k === 'CreatureCmd.GainMaxHp') add(i, { op: 'maxhp', amt: amount(A[1], locals) });
    else if (k === 'CreatureCmd.Stun') add(i, { op: 'stun', to: who(A[0] || '') });
    else if (k === 'CardCmd.Exhaust') add(i, { op: 'exhaust' });
    else if (/^CardCmd\.(Discard|DiscardAndDraw)$/.test(k)) add(i, { op: 'discard' });
    else if (k === 'CardCmd.Upgrade') add(i, { op: 'upgrade' });
    else if (k === 'CardCmd.AutoPlay' || k === 'CardPileCmd.AutoPlayFromDrawPile') add(i, { op: 'autoplay' });
    else if (/AddGeneratedCards?ToCombat|^CardPileCmd\.(Add|AddToCombatAndPreview)$/.test(k)) add(i, { op: 'addcard' });
    else if (/^CardSelectCmd\./.test(k)) add(i, { op: 'choose' });
    else if (/ArrowCmd\.(ShootArrowAtTarget|TryShootArrow)/.test(k)) add(i, { op: 'arrow' });
  }
  for (const m of b.matchAll(/\bShiv\.CreateInHand\s*\(/g)) {
    const A = args(b, m.index + m[0].length - 1).list;
    add(m.index, { op: 'shiv', amt: A.length >= 3 ? amount(A[1], locals) : { n: 1 } });
  }
  return ops;
}

const result = { cards: {}, potions: {} };
const read = (dir, re) => fs.readdirSync(path.join(root, dir)).filter(f => f.endsWith('.cs')).sort().map(f => [f.slice(0, -3), fs.readFileSync(path.join(root, dir, f), 'utf8'), re]);
for (const [name, src, re] of read('MegaCrit.Sts2.Core.Models.Cards', /\bTask OnPlay\s*\([^)]*\)/)) {
  if (/abstract class/.test(src)) continue;
  const ops = parse(src, re); if (ops && ops.length) result.cards[name] = ops;
}
for (const [name, src, re] of read('MegaCrit.Sts2.Core.Models.Potions', /\bTask OnUse\s*\([^)]*\)/)) {
  const ops = parse(src, re); if (ops && ops.length) result.potions[name] = ops;
}
const ser = o => '{\n' + Object.entries(o).map(([k, v]) => `    ${JSON.stringify(k)}: ${JSON.stringify(v)}`).join(',\n') + '\n  }';
fs.writeFileSync(out, `{\n  "cards": ${ser(result.cards)},\n  "potions": ${ser(result.potions)}\n}\n`);
const all = Object.values(result.cards).flat();
console.log(`${Object.keys(result.cards).length} cards, ${Object.keys(result.potions).length} potions, ${all.length} effects, ${all.filter(o => o.amt && o.amt.x).length} with unreadable amounts`);
