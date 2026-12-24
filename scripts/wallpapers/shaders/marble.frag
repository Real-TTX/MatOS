// Poured paint: the plane bent by itself several times, the folds lit like a glossy surface, a thin vein of gold.
#include "common.glsl"
float field(vec2 p, out vec2 q, out vec2 r) { q = vec2(fbm(p, 4), fbm(p + vec2(5.2, 1.3), 4)); r = vec2(fbm(p + 2.6 * q + vec2(1.7, 9.2), 4), fbm(p + 2.6 * q + vec2(8.3, 2.8), 4)); return fbm(p + 3.2 * r, 4); }
vec3 render(vec2 frag) {
  vec2 uv = (frag - .5 * uRes) / (.5 * uRes.y), p = uv * .56 * rot(-.42) + vec2(4.2, 1.9), q, r, a, b;
  float f = field(p, q, r), e = .006; vec3 n = normalize(vec3(f - field(p + vec2(e, 0.), a, b), f - field(p + vec2(0., e), a, b), e * 3.6));
  float layers = .5 + .5 * sin(f * 60. + r.x * 7.);
  vec3 c = mix(vec3(.93, .90, .88), vec3(.98, .70, .62), smoothstep(.42, .66, r.x));
  c = mix(c, vec3(.16, .34, .56), smoothstep(.40, .56, q.y) * smoothstep(.36, .52, f));
  c = mix(c, vec3(.52, .78, .80), smoothstep(.50, .68, r.y) * .8);
  c = mix(c, vec3(.97, .95, .93), smoothstep(.56, .40, f) * .75);
  c *= mix(.90, 1.04, layers);
  float vein = smoothstep(.009, .003, abs(f - .47)) + .8 * smoothstep(.005, .001, abs(f - .53)); vein *= smoothstep(.35, .60, vnoise(p * 3.1 + 7.));
  vec3 l = normalize(vec3(-.55, .65, .62)), h = normalize(l + vec3(0., 0., 1.)); float d = sat(dot(n, l)), s = pow(sat(dot(n, h)), 70.);
  vec3 gold = mix(vec3(.55, .33, .10), vec3(1., .82, .48), sat(d * 1.2 + s)); c = mix(c * (.52 + .66 * d), gold, sat(vein) * .85); c += s * .20;
  return sat(pow(max(c, 0.), vec3(1.06)));
}
