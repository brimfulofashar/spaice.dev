// Makes the app's own tick (U+2714), which the monospace font doesn't have: 45° strokes, as thick and as wide as the
// font's own ×, in its cell of 1200 by 2048 units. Its ✓ (U+2713) is narrow and slanted, and looks like another font's.
// Run `node signs.js` here; it writes signs-regular.ttf and signs-bold.ttf.
const fs = require('fs'), path = require('path');
const EM = 2048, CELL = 1200, UP = 1900, DOWN = 480, SIGN = 0x2714;

const u16 = (...n) => { const b = Buffer.alloc(n.length * 2); n.forEach((x, i) => b.writeUInt16BE(x & 0xffff, i * 2)); return b; };
const u32 = (...n) => { const b = Buffer.alloc(n.length * 4); n.forEach((x, i) => b.writeUInt32BE(x >>> 0, i * 4)); return b; };
const pad = b => Buffer.concat([b, Buffer.alloc(-b.length & 3)]);

/** A shape of straight lines, clockwise. */
function glyph(points) {
    const xs = points.map(p => p[0]), ys = points.map(p => p[1]);
    const box = [Math.min(...xs), Math.min(...ys), Math.max(...xs), Math.max(...ys)];
    const steps = all => u16(...all.map((v, i) => v - (all[i - 1] ?? 0)));
    return { box, points: points.length, data: pad(Buffer.concat([u16(1, ...box, points.length - 1, 0), Buffer.alloc(points.length, 1), steps(xs), steps(ys)])) };
}

/** @param thick How thick the strokes are, across. */
function tick(thick) {
    const [left, right, middle] = [121, 1079, 688];   // where × is
    const k = thick / 2 / Math.SQRT2, m = thick / Math.SQRT2;
    const arms = right - left - 2 * k, s = arms * 0.31, l = arms - s;
    const x = left + k + s, y = middle - (l + k - m) / 2;
    return glyph([[x, y - m], [x - s - k, y + s - k], [x - s + k, y + s + k], [x, y + m], [x + l - k, y + l + k], [x + l + k, y + l - k]].map(p => p.map(Math.round)));
}

function font(weight, style, thick) {
    const t = tick(thick), none = glyph([[121, 0], [121, 1400], [1079, 1400], [1079, 0]]), bold = weight >= 700;
    const names = [[1, 'Spaice Signs'], [2, style], [3, `Spaice Signs ${style}`], [4, `Spaice Signs ${style}`], [5, 'Version 1.0'], [6, `SpaiceSigns-${style}`]]
        .map(([id, text]) => [id, Buffer.from(text, 'utf16le').swap16()]);
    let at = 0;
    const tables = {
        'OS/2': Buffer.concat([u16(4, CELL, weight, 5, 0, 650, 700, 0, 140, 650, 700, 0, 480, 100, 500, 0), Buffer.from([2, 11, bold ? 8 : 6, 9, 2, 0, 0, 2, 0, 4]),
            u32(0, 0, 0, 0), Buffer.from('SPCE'), u16(bold ? 0x20 : 0x40, SIGN, SIGN, UP, -DOWN, 0, UP, DOWN), u32(1, 0), u16(1060, 1420, 0, 32, 1)]),
        cmap: Buffer.concat([u16(0, 1, 3, 1), u32(12), u16(4, 32, 0, 4, 4, 1, 0, SIGN, 0xffff, 0, SIGN, 0xffff, 1 - SIGN, 1, 0, 0)]),
        glyf: Buffer.concat([none.data, t.data]),
        head: Buffer.concat([u32(0x10000, 0x10000, 0, 0x5f0f3cf5), u16(3, EM), u32(0, 0, 0, 0), u16(...[0, 1].map(i => Math.min(none.box[i], t.box[i])), ...[2, 3].map(i => Math.max(none.box[i], t.box[i])), bold ? 1 : 0, 6, 2, 1, 0)]),
        hhea: u16(1, 0, UP, -DOWN, 0, CELL, 121, 121, 1079, 1, 0, 0, 0, 0, 0, 0, 0, 2),
        hmtx: u16(CELL, none.box[0], CELL, t.box[0]),
        loca: u32(0, none.data.length, none.data.length + t.data.length),
        maxp: u16(1, 0, 2, Math.max(none.points, t.points), 1, 0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0),
        name: Buffer.concat([u16(0, names.length, 6 + 12 * names.length), ...names.map(([id, b]) => u16(3, 1, 0x409, id, b.length, (at += b.length) - b.length)), ...names.map(n => n[1])]),
        post: Buffer.concat([u32(0x30000, 0), u16(-140, 100), u32(1, 0, 0, 0, 0)]),
    };
    const sum = b => { let n = 0; for (let i = 0; i < b.length; i += 4) n = (n + b.readUInt32BE(i)) >>> 0; return n; };
    const tags = Object.keys(tables);
    let offset = 12 + 16 * tags.length;
    const list = tags.map(tag => {
        const b = pad(tables[tag]), row = Buffer.concat([Buffer.from(tag), u32(sum(b), offset, tables[tag].length)]);
        offset += b.length;
        return row;
    });
    const file = Buffer.concat([u32(0x10000), u16(tags.length, 128, 3, tags.length * 16 - 128), ...list, ...tags.map(tag => pad(tables[tag]))]);
    const head = 12 + 16 * tags.length + tags.slice(0, tags.indexOf('head')).reduce((n, tag) => n + pad(tables[tag]).length, 0);
    file.writeUInt32BE((0xb1b0afba - sum(file)) >>> 0, head + 8);
    fs.writeFileSync(path.join(__dirname, `signs-${style.toLowerCase()}.ttf`), file);
}

font(400, 'Regular', 178);
font(700, 'Bold', 248);
