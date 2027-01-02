// Runs inside Node while a project's tests run, and notes what each function of the project is given. It changes nothing
// in the project: the calls are added to the code as it is loaded. Whatever goes wrong here must not stop a test.
// An older Node has to be able to read this file, to find that it is too old: no ?. and ?? here.
'use strict'
try {
  const dir = process.env.SPAICE_RECORD
  // What is measured or stopped at has to be the code as it is written.
  const watched = process.env.NODE_V8_COVERAGE || process.execArgv.some(a => /^--(experimental-test-coverage|cpu-prof|inspect|inspect-brk|inspect-wait)(=|$)/.test(a))
  const isNew = Number(process.versions.node.split('.')[0]) >= 18 // what is added to the code needs 16.11
  if (dir && isNew && !watched && !globalThis.__spaice) start(dir)
} catch {}

function start(dir) {
  const fs = require('fs')
  const path = require('path')
  const Module = require('module')
  const { types } = require('util')
  const plan = JSON.parse(fs.readFileSync(path.join(dir, 'plan.json'), 'utf8'))
  const same = process.platform === 'win32' ? s => s.replace(/\\/g, '/').toLowerCase() : s => s
  const roots = [...new Set([same(plan.root), same(fs.realpathSync.native(plan.root))])]
  const files = new Map(Object.entries(plan.files).map(([name, f]) => [same(name), f]))

  const classes = new WeakMap() // a class, and its number
  const given = new Map() // a function's number, and what each of its parameters was given
  const fields = new Map() // a class's number, and what its objects hold
  let patched = 0
  let built = false // some of the project's code came from elsewhere than its files: compiled, for example
  let busy = false

  // ---------- the code ----------

  function hash(text) {
    let h = 2166136261
    for (let i = 0; i < text.length; i++) h = Math.imul(h ^ text.charCodeAt(i), 16777619)
    return h >>> 0
  }

  function patch(file, text) {
    if (typeof text !== 'string') return text
    const name = same(file)
    const root = roots.find(r => name.startsWith(r + '/'))
    const f = root && files.get(name.slice(root.length + 1))
    if (!f || f.length !== text.length || f.hash !== hash(text)) {
      if (root && !name.includes('/node_modules/')) built = true
      return text
    }
    let made = ''
    let at = 0
    for (const [offset, call] of f.calls) {
      made += text.slice(at, offset) + call
      at = offset
    }
    if (patched++ === 0) fs.writeFileSync(path.join(dir, 'used'), '') // known also when the run crashes
    return made + text.slice(at)
  }

  const compile = Module.prototype._compile
  Module.prototype._compile = function (text, file, ...rest) {
    let code = text
    try { code = patch(file, text) } catch {}
    return compile.call(this, code, file, ...rest)
  }
  if (plan.modules && Module.registerHooks) {
    const { fileURLToPath } = require('url')
    Module.registerHooks({
      load(url, context, next) {
        const got = next(url, context)
        try {
          if (got.source != null && url.startsWith('file:') && /^module|typescript$/.test(got.format)) {
            const text = typeof got.source === 'string' ? got.source : Buffer.from(got.source).toString('utf8')
            const code = patch(fileURLToPath(url), text)
            if (code !== text) return { ...got, source: code }
          }
        } catch {}
        return got
      },
    })
  }

  // ---------- what a value is ----------

  // s n b i y: text, number, yes or no, big number, symbol. f: a function. ['C', n]: an object of that class, ['K', n]: the
  // class itself, ['O', name]: one of another class. ['A', items], ['M', keys, values], ['P']: a promise. ['S', { … }]: an
  // object without a class. '?': it can't be told.
  function kind(value, depth) {
    switch (typeof value) {
      case 'string': return 's'
      case 'number': return 'n'
      case 'boolean': return 'b'
      case 'bigint': return 'i'
      case 'symbol': return 'y'
      case 'function': return classes.has(value) ? ['K', classes.get(value)] : types.isProxy(value) || Object.keys(value).length > 0 ? '?' : 'f'
      case 'undefined': return null
    }
    if (value === null) return null
    if (types.isProxy(value)) return '?'
    let first = Object.getPrototypeOf(value)
    let maker = null
    for (let p = first, n = 0; p && n < 20; p = Object.getPrototypeOf(p), n++) {
      if (types.isProxy(p)) return '?'
      const made = (Object.getOwnPropertyDescriptor(p, 'constructor') || {}).value
      if (typeof made !== 'function') continue
      if (classes.has(made)) {
        const id = classes.get(made)
        look(id, value, depth)
        return ['C', id]
      }
      maker = maker || made
    }
    if (Array.isArray(value)) return ['A', depth > 2 ? ['?'] : all(value.slice(0, 5), depth + 1)]
    if (types.isMap(value)) {
      const some = []
      for (const entry of Map.prototype.entries.call(value)) if (some.push(entry) === 5) break
      return ['M', depth > 2 ? ['?'] : all(some.map(e => e[0]), depth + 1), depth > 2 ? ['?'] : all(some.map(e => e[1]), depth + 1)]
    }
    if (types.isSet(value)) {
      const some = []
      for (const item of Set.prototype.values.call(value)) if (some.push(item) === 5) break
      return ['A', depth > 2 ? ['?'] : all(some, depth + 1)]
    }
    if (types.isPromise(value)) return ['P']
    if (first === null || Object.getPrototypeOf(first) === null) {
      const shape = {}
      if (depth > 2) return '?'
      for (const key of Object.keys(value).slice(0, 40)) {
        if (!isName.test(key)) continue // it is data then
        const held = Object.getOwnPropertyDescriptor(value, key)
        shape[key] = held && 'value' in held ? all([held.value], depth + 1) : ['?']
      }
      return ['S', shape]
    }
    return maker && maker.name ? ['O', String(maker.name)] : '?'
  }

  const isName = /^[A-Za-z_$][\w$]{0,60}$/

  function all(values, depth) {
    const found = new Map()
    for (const v of values) add(found, kind(v, depth))
    return [...found.values()]
  }

  function add(found, what) {
    if (what === null) return
    const key = typeof what === 'string' ? what : JSON.stringify(what)
    if (!found.has(key) && found.size < 24) found.set(key, what)
  }

  // Calls in a loop are all alike: after the first ones only some are looked at.
  const counts = n => n < 64 || n % 512 === 0 || (n & (n - 1)) === 0

  function look(id, value, depth) {
    if (depth > 2) return
    let held = fields.get(id)
    if (!held) fields.set(id, held = { n: 0, of: new Map() })
    if (!counts(held.n++)) return
    for (const key of Object.keys(value).slice(0, 80)) {
      const at = Object.getOwnPropertyDescriptor(value, key)
      if (!at || !('value' in at) || !isName.test(key)) continue
      if (!held.of.has(key)) held.of.set(key, new Map())
      add(held.of.get(key), kind(at.value, depth + 1))
    }
  }

  function note(id, values, made) {
    if (busy) return
    busy = true
    try {
      if (made && !classes.has(made)) classes.set(made, id)
      let seen = given.get(id)
      if (!seen) given.set(id, seen = { n: 0, of: values.map(() => new Map()) })
      if (counts(seen.n++)) for (let i = 0; i < values.length; i++) add(seen.of[i], kind(values[i], 0))
    } catch {} finally { busy = false }
  }
  note.c = (id, made) => { try { classes.set(made, id) } catch {} }
  Object.defineProperty(globalThis, '__spaice', { value: note, enumerable: false, configurable: true })

  // ---------- at the end ----------

  process.on('exit', () => {
    try {
      if (!patched) return
      const out = { built, given: {}, fields: {} }
      for (const [id, seen] of given) out.given[id] = seen.of.map(of => [...of.values()])
      for (const [id, held] of fields) out.fields[id] = Object.fromEntries([...held.of].map(([k, of]) => [k, [...of.values()]]))
      const thread = require('worker_threads').threadId
      fs.writeFileSync(path.join(dir, `seen-${process.pid}-${thread}.json`), JSON.stringify(out))
    } catch {}
  })
}
