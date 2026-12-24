// Dunes in the low sun: a height field with sharp crests, marched, with real shadows and the ripples of the wind.
#include "common.glsl"
const vec3 SUN = normalize(vec3(-.86, .25, .42));
float crest(float x, float s) { x = fract(x); return x < s ? smoothstep(0., 1., x / s) * (.35 + .65 * x / s) : pow(1. - (x - s) / (1. - s), 1.25); }
float map(vec2 p) {
  vec2 w = vec2(fbm(p * .10 + 3., 3), fbm(p * .10 + 11., 3)) - .5; float amp = .45 + 1.1 * vnoise(p * .055 + 5.);
  float h = crest(dot(p, vec2(.105, .038)) + w.x * 2.6, .72) * 2.7 * amp; h += crest(dot(p, vec2(.22, -.10)) + w.y * 2.2 + 4., .68) * .62 * vnoise(p * .13 + 9.); return h + fbm(p * .30, 3) * .30;
}
vec3 render(vec2 frag) {
  vec2 uv = (frag - .5 * uRes) / (.5 * uRes.y); vec3 ro = vec3(-4., 5.6, -7.), rd = ray(uv, ro, vec3(0.6, 3.2, 12.), 1.75, 0.);
  float su = sat(dot(rd, SUN)); vec3 sky = mix(vec3(1., .72, .47), vec3(.26, .46, .74), pow(sat(rd.y * 1.9 + .06), .52)) + vec3(1., .55, .25) * pow(su, 7.) * .5; sky += vec3(1., .9, .82) * smoothstep(.54, .82, fbm(vec2(rd.x / (rd.y + .12) * 1.1, rd.y / (rd.y + .12) * 7.) + 3., 6)) * .16;
  float t = .2, h = 1.; for (int i = 0; i < 260; i++) { vec3 p = ro + rd * t; h = p.y - map(p.xz); if (h < .0012 * t || t > 190.) break; t += h * .42; }
  if (t > 190.) return aces(sky * .82);
  vec3 p = ro + rd * t; float e = .012 + .0025 * t; vec3 n = normalize(vec3(map(p.xz - vec2(e, 0)) - map(p.xz + vec2(e, 0)), 2. * e, map(p.xz - vec2(0, e)) - map(p.xz + vec2(0, e))));
  float rp = dot(p.xz, vec2(1.1, .35)) * 7.5 + fbm(p.xz * .9, 4) * 9., near = exp(-t * .15); vec3 rn = normalize(n + vec3(1., 0., .32) * cos(rp) * .17 * near * smoothstep(.72, .95, n.y));
  rn = normalize(rn + (hash33(floor(p * 90.)) - .5) * .12 * near);
  float sh = 1.; { float j = hash12(frag + uSeed * 4.3), q = .06 + .12 * j; for (int i = 0; i < 150; i++) { vec3 s = p + n * .05 + SUN * q; float d = s.y - map(s.xz); if (d < 0.) { sh = 0.; break; } sh = min(sh, 12. * (d + .015) / q); q += max(d * .35, .035) * (.7 + .6 * j); if (q > 30.) break; } sh = smoothstep(0., 1., sh); }
  float d = sat(dot(rn, SUN)) * sh, am = .5 + .5 * n.y; vec3 sand = mix(vec3(.80, .43, .20), vec3(.92, .60, .33), fbm(p.xz * .4, 4));
  vec3 c = sand * (d * vec3(3.1, 2.25, 1.45) + am * vec3(.20, .25, .42) + sat(dot(n, normalize(vec3(-SUN.x, .2, -SUN.z)))) * vec3(.13, .07, .04)); c += vec3(1., .8, .5) * pow(sat(dot(reflect(rd, rn), SUN)), 14.) * .20 * sh;
  float f = 1. - exp(-pow(t * .0125, 1.35)); c = mix(c, mix(vec3(1., .70, .46), vec3(1., .82, .55), pow(su, 3.)) * .95, f); return aces(c * .72);
}
