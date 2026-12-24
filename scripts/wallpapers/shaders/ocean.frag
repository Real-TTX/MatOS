// Under the sea: the surface from below, the sun breaking through it, shafts of light, floating particles, rocks and the blue that swallows them.
#include "common.glsl"
float waves(vec2 p) { float s = 0., a = .5; mat2 m = mat2(1.5, 1.1, -1.1, 1.5); for (int i = 0; i < 6; i++) { s += a * (1. - abs(2. * vnoise(p) - 1.)); p = m * p + 3.7; a *= .5; } return s; }
float caust(vec2 p) { vec2 w = vec2(vnoise(p * 1.1 + 3.), vnoise(p * 1.1 + 8.)); p += w * 1.4; float a = 1. - abs(2. * vnoise(p * 1.5) - 1.), b = 1. - abs(2. * vnoise(p * 2.3 + 9.) - 1.); return pow(a * b, 3.) * 3.; }
float bed(vec2 p) { return -2.75 + 1.5 * pow(fbm(p * .30 + 5., 6), 1.5) + 1.9 * smoothstep(1.2, 5.5, abs(p.x - .6)) * fbm(p * .55 + 2., 6); }
vec3 render(vec2 frag) {
  vec2 uv = (frag - .5 * uRes) / (.5 * uRes.y); vec3 ro = vec3(0., 0., 0.), rd = ray(uv, ro, vec3(0., .34, 1.), 1.25, 0.), SUN = normalize(vec3(-.30, .86, .62)); float H = 2.6;
  vec3 deep = vec3(.0015, .020, .055), mid = vec3(.006, .105, .190), c = mix(deep, mid, smoothstep(-.55, .75, rd.y)); float t = 40.;
  if (rd.y > .02) {
    float ts = H / rd.y; vec2 p = rd.xz * ts; float e = .03, w = waves(p * .85); vec3 n = normalize(vec3((w - waves((p + vec2(e, 0)) * .85)) * .55, -e * 1.0, (w - waves((p + vec2(0, e)) * .85)) * .55)); vec3 r = refract(rd, n, 1.33); float win = dot(r, r) > .1 ? 1. : 0.;
    vec3 s = win > 0. ? vec3(.30, .62, .78) * (.55 + .6 * sat(r.y)) + vec3(1., .95, .80) * pow(sat(dot(normalize(r), SUN)), 34.) * 7. : vec3(.008, .12, .19); c = mix(c, s, exp(-ts * .145)); t = ts;
  }
  float tb = .3; bool hit = false; for (int i = 0; i < 150; i++) { vec3 p = ro + rd * tb; float h = p.y - bed(p.xz); if (h < .003 * tb) { hit = true; break; } tb += h * .5; if (tb > 26. || p.y > H) break; }
  if (hit) { t = tb; vec3 p = ro + rd * tb; float e = .01 + .004 * tb; vec3 n = normalize(vec3(bed(p.xz - vec2(e, 0)) - bed(p.xz + vec2(e, 0)), 2. * e, bed(p.xz - vec2(0, e)) - bed(p.xz + vec2(0, e)))); float cr = caust(p.xz * 1.1 + p.y * .4); vec3 alb = mix(vec3(.10, .12, .10), vec3(.34, .30, .22), smoothstep(.75, .95, n.y)) * (.6 + .7 * fbm(p.xz * 6., 5)); vec3 l = alb * (sat(dot(n, SUN)) * vec3(.35, .85, .90) * (.35 + 1.5 * cr) + vec3(.02, .10, .14)); c = mix(mix(deep, mid, .55), l, exp(-tb * vec3(.34, .165, .135))); }
  float sh = 0., st = .16, q = st * hash12(frag + uSeed * 5.1); for (int i = 0; i < 70; i++) { vec3 p = ro + rd * q; if (q > t || p.y > H) break; vec2 s = p.xz + SUN.xz / SUN.y * (H - p.y); float l = pow(waves(s * .62 + 2.), 7.) * 2.4 + .035; sh += l * exp(-q * .17) * exp(-(H - p.y) * .36) * st; q += st; }
  float su = pow(sat(dot(rd, SUN) * .5 + .5), 5.); c += vec3(.16, .62, .78) * sh * (.35 + 1.5 * su);
  for (int l = 0; l < 4; l++) { float s = 5. + 6. * float(l); vec2 p = uv * s + float(l) * 9.1, i = floor(p); vec2 h = hash22(i); float rr = length(p - i - .2 - .6 * h), z = .03 + .05 * hash12(i + 4.); c += vec3(.35, .75, .85) * smoothstep(z, z * .2, rr) * step(.80, hash12(i + 2.2)) * .10 * (.3 + su * 2.); }
  return aces(c * .85);
}
