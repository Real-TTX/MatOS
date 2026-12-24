// A city at night, block by block: the ray walks the grid of the streets, every block has a tower with its own height, windows and roof lights; water or a wet street mirrors it.
// NEON 0: the skyline over the river. NEON 1: down in the street canyon, signs and coloured haze.
#include "common.glsl"
float tall(vec2 c) {
  vec4 h = vec4(hash12(c), hash12(c + 31.), hash12(c + 57.), 0.);
#if NEON
  if (c.x > -1.5 && c.x < .5) return 0.; return 2.6 + 6.5 * h.x * h.x + 2.5 * step(.8, h.y);
#else
  if (c.y < 0.) return 0.; float d = exp(-pow(c.x * .085 + .10, 2.)) + .55 * exp(-pow(c.x * .16 - 2.2, 2.)); return (.35 + .75 * h.x + 3.6 * pow(h.y, 3.) * d + 1.4 * d * h.z) * (.75 + .25 * smoothstep(0., 3., c.y));
#endif
}
vec3 hue(float h) { return h < .30 ? vec3(1., .10, .52) : h < .55 ? vec3(.06, .72, 1.) : h < .72 ? vec3(.52, .18, 1.) : h < .88 ? vec3(1., .42, .10) : vec3(.10, 1., .62); }
vec3 facade(vec2 c, vec3 p, vec3 n, float H) {
  float side = abs(n.x) > .5 ? p.z : p.x, id = hash12(c + 7.); vec2 w = vec2(mix(.040, .085, id), mix(.050, .080, hash12(c + 9.))) * mix(1., .55, float(NEON)), g = vec2(side, p.y) / w, i = floor(g), f = fract(g);
  float lit = step(1. - mix(.16, .52, hash12(c + 13.)), hash12(i + c * 17.3 + n.xz * 5.)) * (.35 + .65 * hash12(i + 3.)), rowf = step(.90, hash12(vec2(i.y, id * 40.))); lit = max(lit, rowf * .55);
  vec2 q = smoothstep(vec2(.10), vec2(.22), f) * smoothstep(vec2(.92), vec2(.78), f); vec3 warm = mix(vec3(1., .62, .28), vec3(.72, .86, 1.), step(.62, hash12(c + 21.)) * .85); vec3 col = vec3(.006, .009, .018) + warm * lit * q.x * q.y * .85;
#if NEON
  col *= .30; vec2 sg = vec2(side, p.y) / vec2(.17, .52), si = floor(sg), sf = fract(sg); float sh = hash12(si + c * 5.1 + n.xz * 3.);
  if (sh > .74 && p.y < 3.4 && p.y > .30) { vec3 k = hue(fract(sh * 23.7)); vec2 a = abs(sf - .5) - vec2(.24 + .16 * fract(sh * 7.), .40); float d = max(a.x, a.y * 2.6), frame = smoothstep(.035, .0, abs(d + .02)); vec2 gl = sf * vec2(3., 9.); float ch = step(.42, hash12(floor(gl * vec2(3., 3.)) + si * 9.)) * step(.16, fract(gl.x)) * step(.16, fract(gl.y)) * step(d, -.07); col = mix(col, k * .16, step(d, 0.)); col += k * (frame * 2.6 + ch * 2.1) + k * .30 * exp(-max(d, 0.) * 7.); }
  col += hue(id) * (smoothstep(.007, .0, abs(p.y - .22 - .05 * id)) * 1.6 + .35 * exp(-abs(p.y - .22 - .05 * id) * 16.));
#else
  col += vec3(1., .5, .2) * exp(-p.y * 9.) * .22; float edge = smoothstep(.05, .0, abs(p.y - H + .03)); col += mix(vec3(.10, .5, 1.), vec3(1., .2, .5), id) * edge * step(.72, hash12(c + 41.)) * 1.2;
#endif
  return col;
}
vec4 march(vec3 ro, vec3 rd) {   // colour and distance; distance < 0: the sky
  vec2 c = floor(ro.xz), st = sign(rd.xz), inv = 1. / max(abs(rd.xz), vec2(1e-5)), sd = (st * (c - ro.xz) + st * .5 + .5) * inv;
  for (int i = 0; i < 110; i++) {
    float H = tall(c), m = .5 - mix(.04, .13, hash12(c + 3.));
#if NEON
    m = .5 - .03 * hash12(c + 3.);
#endif
    if (H > 0.) { vec3 b = vec3(m, H * .5, m), o = ro - vec3(c.x + .5, H * .5, c.y + .5), iv = 1. / rd, k = abs(iv) * b, a = -iv * o - k, z = -iv * o + k; float tn = max(max(a.x, a.y), a.z), tf = min(min(z.x, z.y), z.z); if (tn < tf && tn > 0.) { vec3 n = -sign(rd) * step(a.yzx, a.xyz) * step(a.zxy, a.xyz), p = ro + rd * tn; vec3 col = abs(n.y) > .5 ? vec3(.004, .006, .012) : facade(c, p, n, H); if (hash12(c + 77.) > .86) col += vec3(1., .06, .04) * smoothstep(.10, .0, H - p.y) * .9; return vec4(col, tn); } }
    if (sd.x < sd.y) { sd.x += inv.x; c.x += st.x; } else { sd.y += inv.y; c.y += st.y; }
  }
  return vec4(0., 0., 0., -1.);
}
vec3 haze(vec3 rd, float t) {
#if NEON
  float w = .5 + .5 * sin(rd.x * 5. + t * .35); return mix(vec3(.38, .03, .30), vec3(.02, .22, .40), w) * .62 + vec3(.5, .10, .35) * exp(-pow(length(rd.xy - vec2(0., .06)) * 2.6, 2.)) * .8;
#else
  return mix(vec3(.23, .085, .13), vec3(.030, .045, .12), smoothstep(.0, .40, rd.y));
#endif
}
vec3 sky(vec3 rd) {
#if NEON
  return haze(rd, 20.) * .8;
#else
  float y = max(rd.y, 0.); vec3 c = mix(vec3(.42, .15, .15), vec3(.040, .058, .17), smoothstep(0., .22, y)); c = mix(c, vec3(.006, .011, .046), smoothstep(.12, .75, y)); float cl = smoothstep(.46, .78, fbm(vec2(rd.x / (y + .22) * 1.2, y / (y + .22) * 5.) + 4., 6)); c += vec3(.24, .085, .12) * cl * exp(-y * 4.5) * .55;
  vec3 p = rd * 210., i = floor(p); return c + vec3(.8, .88, 1.) * pow(hash13(i), 70.) * 3. * exp(-dot(p - i - .5, p - i - .5) * 60.) * smoothstep(.15, .5, y);
#endif
}
vec3 scene(vec3 ro, vec3 rd) {
  vec4 h = march(ro, rd); float dn;
#if NEON
  dn = .085;
#else
  dn = .034;
#endif
  return h.w < 0. ? sky(rd) : mix(haze(rd, h.w), h.rgb * 1.5, exp(-h.w * dn));
}
vec3 render(vec2 frag) {
  vec2 uv = (frag - .5 * uRes) / (.5 * uRes.y); float j = hash12(frag + uSeed * 3.7);
#if NEON
  vec3 ro = vec3(-.12, .50, .3), rd = ray(uv, ro, vec3(.10, 1.18, 6.), 1.35, .02);
#else
  vec3 ro = vec3(0., .62, -9.5), rd = ray(uv, ro, vec3(.6, 1.75, 6.), 1.75, 0.);
#endif
  float tg = rd.y < 0. ? -ro.y / rd.y : 1e9; vec4 h = march(ro, rd); vec3 c;
  if (h.w > 0. && h.w < tg || rd.y >= 0.) c = scene(ro, rd);
  else {
    vec3 p = ro + rd * tg; vec3 a = vec3(j, hash12(frag + uSeed * 9.1), hash12(frag + uSeed * 5.3)) - .5;
#if NEON
    float pud = smoothstep(.42, .60, fbm(p.xz * vec2(3.2, 1.6), 5)); vec3 n = normalize(vec3(a.x * mix(.20, .02, pud), 1., a.z * mix(.55, .05, pud))); vec3 r = reflect(rd, n); r.y = abs(r.y); float fr = .10 + .9 * pow(1. - sat(-rd.y), 3.); c = scene(p + vec3(0, .002, 0), r) * mix(.30, .85, pud) * (.35 + fr) + vec3(.004, .006, .010); c = mix(haze(rd, tg), c, exp(-tg * .085));
#else
    vec2 q = p.xz * vec2(1.4, 3.4); vec3 n = normalize(vec3((fbm(q * 2.3, 4) - .47) * .13 + a.x * .025, 1., (fbm(q * 2.3 + 9., 4) - .47) * .30 + a.z * .12)); vec3 r = reflect(rd, n); r.y = abs(r.y) + .002; c = scene(p, r) * vec3(.62, .70, .86) * (.22 + .78 * pow(1. - sat(-rd.y), 5.)) + vec3(.002, .005, .012);
#endif
  }
#if NEON
  vec2 rn = vec2(uv.x * 58. + uv.y * 4., uv.y * 2.1); float dr = pow(vnoise(rn + 3.), 9.) + pow(vnoise(rn * vec2(1.9, 1.6) + 40.), 11.); c += vec3(.42, .40, .62) * dr * .06; return aces(c * 1.25);
#else
  return aces(c * 1.35);
#endif
}
