// A cloud of gas lit by the young stars in it: a volume marched front to back, denser gas in front takes the light away.
#include "common.glsl"
float dens(vec3 p) { vec3 q = p * .85; float w = gfbm(q * .9 + 3., 4); float d = fbm(q * 1.25 + vec3(w * 1.7, -w * 1.1, w) + 11., 6); float shell = exp(-pow((length(p * vec3(.62, 1.05, 1.)) - 1.25) * 1.25, 2.)); return smoothstep(.485, .74, d + shell * .13 - .055) * 1.5; }
vec3 stars(vec2 uv, float n, float t) { vec3 c = vec3(0.); for (int l = 0; l < 3; l++) { float s = n + float(l) * 41.; vec2 p = uv * s, i = floor(p); vec2 h = hash22(i + float(l) * 17.); float m = pow(hash12(i + 3.7 + float(l)), t) * 5.; float r = length(p - i - .25 - .5 * h); c += mix(vec3(.6, .74, 1.), vec3(1., .82, .66), hash12(i + 8.)) * m * (exp(-r * r * 160.) + .02 * exp(-r * 9.)); } return c; }
vec3 flare(vec2 d, float s) { float r = length(d); return vec3(1.) * (s * .0009 / (r * r + .00016) + s * .010 * exp(-abs(d.x) * 420.) * exp(-abs(d.y) * 16.) * 7. + s * .010 * exp(-abs(d.y) * 420.) * exp(-abs(d.x) * 16.) * 7.); }
vec3 render(vec2 frag) {
  vec2 uv = (frag - .5 * uRes) / (.5 * uRes.y);
  vec3 ro = vec3(0., 0., -3.6), rd = normalize(vec3(uv - vec2(.30, .05), 1.75)); rd.xy *= rot(-.35);
  vec3 L1 = vec3(.10, .12, .05), L2 = vec3(-1.35, -.55, .45), col = vec3(0.); float T = 1.;
  float st = .055, t = 1.6 + st * hash12(frag + uSeed * 7.3);
  for (int i = 0; i < 84; i++) {
    vec3 p = ro + rd * t; float d = dens(p);
    if (d > .004) {
      float r1 = length(p - L1), r2 = length(p - L2);
      float s1 = exp(-dens(mix(p, L1, .22)) * 1.5), s2 = exp(-dens(mix(p, L2, .25)) * 1.5);
      vec3 e = vec3(.20, .52, 1.) * 1.35 * s1 / (.10 + r1 * r1 * 1.25) + vec3(1., .16, .22) * .95 * s1 / (.55 + r1 * r1 * .85) + vec3(1., .50, .22) * .62 * s2 / (.10 + r2 * r2 * 2.2);
      e += vec3(.12, .035, .20) * .20; float a = 1. - exp(-d * st * 7.5); col += T * a * e * .50; T *= 1. - a;
    }
    t += st; if (T < .02) break;
  }
  col += T * (vec3(.004, .005, .014) + stars(uv, 34., 34.) * 1.1);
  col += stars(uv + 9., 20., 60.) * .7 + vec3(.74, .86, 1.) * (flare(uv - vec2(.405, .16), 1.) + flare(uv - vec2(.25, .02), .22) + flare(uv - vec2(.56, .30), .12)) + vec3(1., .80, .62) * flare(uv - vec2(-1.02, .06), .34);
  return aces(col * .95);
}
