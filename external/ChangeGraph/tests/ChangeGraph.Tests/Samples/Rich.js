// Utility module
import { x } from "./x.js";

/**
 * Doc comment for a function.
 */
export function a(n) {
  const re = /\{[^}]*\}/g;
  return `value: ${n} { not a block }`.replace(re, "");
}

export default class Store {
  static count = 0
  #secret = 1

  constructor(name) {
    this.name = name
  }

  get size() {
    return this.items.length
  }

  async load(url) {
    const r = await fetch(url)
    return r.json()
  }

  static create() {
    return new Store("x")
  }
}

const handler = (e) => {
  console.log(e)
}

let counter = 0
var legacy = function () {
  return 1
}

function* gen() {
  yield 1
}
