// Peaks above a sea of clouds at sunrise: terrain from noise damped by its own slope (as erosion leaves it), snow where it can lie, haze by distance.
#include "common.glsl"
const vec3 SUN = normalize(vec3(-.72, .22, .52));
vec3 nd(vec2 x) { vec2 i = floor(x), f = fract(x), u = f * f * f * (f * (f * 6. - 15.) + 10.), du = 30. * f * f * (f * (f - 2.) + 1.); float a = hash12(i), b = hash12(i + vec2(1, 0)), c = hash12(i + vec2(0, 1)), d = hash12(i + 1.); return vec3(a + (b - a) * u.x + (c - a) * u.y + (a - b - c + d) * u.x * u.y, du * (vec2(b - a, c - a) + (a - b - c + d) * u.yx)); }
float map(vec2 p, int oct) { vec2 q = p * .135 + vec2(3.4, 7.9), d = vec2(0.); float a = 0., b = 1.; for (int i = 0; i < oct; i++) { vec3 n = nd(q); d += n.yz; a += b * n.x / (1. + dot(d, d)); b *= .5; q = mat2(1.6, -1.2, 1.2, 1.6) * q; } return pow(a, 1.55) * 3.7; }
float cloud(vec2 p) { vec2 w = vec2(fbm(p * .35, 4), fbm(p * .35 + 7., 4)); return 1.75 + fbm(p * .55 + w * 2.2, 6) * .95; }
vec3 render(vec2 frag) {
  vec2 uv = (frag - .5 * uRes) / (.5 * uRes.y); vec3 ro = vec3(-1.5, 0., -9.); ro.y = max(4.6, map(ro.xz, 6) + 1.); vec3 rd = ray(uv, ro, ro + vec3(2.9, -1.55, 15.), 1.9, 0.);
  float su = sat(dot(rd, SUN)); vec3 sky = mix(vec3(1., .60, .42), vec3(.13, .24, .52), pow(sat(rd.y * 2.2 + .10), .55)) + vec3(1., .50, .20) * pow(su, 6.) * .7 + vec3(1., .8, .5) * pow(su, 90.) * .5;
  sky = mix(sky, vec3(1., .62, .52), smoothstep(.50, .78, fbm(vec2(rd.x / (rd.y + .16) * .9, 5. * rd.y / (rd.y + .16)) + 5., 6)) * .38);
  float t = 1.; bool hit = false; for (int i = 0; i < 300; i++) { vec3 p = ro + rd * t; float h = p.y - map(p.xz, 9); if (h < .0010 * t) { hit = true; break; } t += h * .34; if (t > 75.) break; }
  vec3 c = sky; if (!hit) t = 75.;
  if (hit) {
    vec3 p = ro + rd * t; float e = .0022 * t + .001; vec3 n = normalize(vec3(map(p.xz - vec2(e, 0), 12) - map(p.xz + vec2(e, 0), 12), 2. * e, map(p.xz - vec2(0, e), 12) - map(p.xz + vec2(0, e), 12)));
    float sh = 1., q = .05; for (int i = 0; i < 60; i++) { vec3 s = p + SUN * q; float d = s.y - map(s.xz, 7); if (d < 0.) { sh = 0.; break; } sh = min(sh, 14. * d / q); q += max(.05, d * .5); if (q > 14.) break; } sh = smoothstep(0., 1., sh);
    float sn = smoothstep(.50, .70, n.y + .16 * (fbm(p.xz * 5., 4) - .5) + .07 * (p.y - 2.)); vec3 rock = mix(vec3(.10, .085, .085), vec3(.23, .19, .17), fbm(vec2(p.y * 9., p.x * 2.), 5)); vec3 alb = mix(rock, vec3(.88, .91, .97), sn);
    float d = sat(dot(n, SUN)) * sh; c = alb * (d * vec3(3.9, 2.35, 1.45) + (.5 + .5 * n.y) * vec3(.17, .25, .46) + sat(dot(n, vec3(-SUN.x, 0., -SUN.z))) * vec3(.10, .07, .08));
    c = mix(c, mix(vec3(.60, .50, .62), vec3(1.05, .62, .40), pow(su, 2.5)), 1. - exp(-pow(t * .026, 1.7)));
  }
  float tc = (2.75 - ro.y) / rd.y; if (rd.y < 0.) {   // the clouds in the valleys: a soft height field
    float s = max(tc, 0.); for (int i = 0; i < 40; i++) { vec3 p = ro + rd * s; float h = p.y - cloud(p.xz); if (h < .004) break; s += h * .6; }
    if (s < t && s < 75.) { vec3 p = ro + rd * s; float e = .06, h = cloud(p.xz); vec3 n = normalize(vec3(h - cloud(p.xz + vec2(e, 0)), e * .8, h - cloud(p.xz + vec2(0, e)))); float d = sat(dot(n, SUN) * .75 + .25);
      vec3 cc = mix(vec3(.30, .34, .56), vec3(1.30, .86, .66), d) + vec3(.5, .22, .08) * pow(su, 4.); cc = mix(cc, mix(vec3(.72, .56, .62), vec3(1.05, .62, .40), pow(su, 2.5)), 1. - exp(-pow(s * .026, 1.7))); c = mix(c, cc, smoothstep(0., .55, (t - s) * .7)); }
  }
  return aces(c * .72);
}
