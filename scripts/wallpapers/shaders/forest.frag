// Pines in the morning fog: rows of trees one behind another, each paler than the one before it, the sun in the haze.
#include "common.glsl"
float pine(vec2 p, float s, float id) { float y = p.y / s; if (y < -.2 || y > 1.) return 0.; float k = 1. - y, sd = step(0., p.x) * 5. + id, a = abs(p.x / s), yy = y + a * (.30 + .25 * k) + .012 * vnoise(vec2(p.x / s * 60., id));
  float w = .004 + .150 * pow(k, .92) * (.86 + .28 * hash11(id + 3.)); float t1 = 1. - fract(yy * 21. + hash11(sd) * .6), t2 = 1. - fract(yy * 47. + hash11(sd + 2.));
  w *= .34 + .62 * t1 * (.55 + .75 * hash11(floor(yy * 21. + hash11(sd) * .6) + sd * 3.)) + .22 * t2; w += (vnoise(vec2(p.x / s * 210., y * 150. + sd)) - .5) * .040 * sqrt(k); return smoothstep(.004, -.004, a - max(w, .0035)); }
vec3 render(vec2 frag) {
  vec2 uv = (frag - .5 * uRes) / (.5 * uRes.y), sp = vec2(-.52, .46); float r = length((uv - sp) * vec2(1., 1.05));
  vec3 hi = vec3(.52, .66, .74), lo = vec3(.96, .84, .70), c = mix(lo, hi, smoothstep(-.35, 1., uv.y)) + vec3(1., .72, .40) * exp(-r * 1.9) * .42; c = mix(c, vec3(1., .97, .88), smoothstep(.115, .085, r) * .8 + exp(-r * 6.5) * .5);
  vec3 fogc = mix(vec3(.95, .85, .73), vec3(.74, .80, .82), smoothstep(-.2, 1.1, length(uv - sp)));
  for (int l = 0; l < 10; l++) {
    float k = float(l) / 9., z = mix(4.6, .60, pow(k, .72)), x = uv.x * z + float(l) * 7.31, ground = (-.10 - .74 * pow(k, 1.35)) + (.24 * (1. - k * .55)) * (fbm(vec2(x * .33, float(l) * 3.1), 4) * 2. - .9) * (1.1 - .3 * k);
    float cov = smoothstep(.004, -.004, uv.y - ground), sp1 = mix(.21, .34, k);
    for (int j = -2; j <= 2; j++) { float i = floor(x / sp1) + float(j); vec2 h = hash21(i * 1.7 + float(l) * 91.); float tx = (i + .5 + (h.x - .5) * .9) * sp1, gx = (tx - float(l) * 7.31) / z, gy = (-.10 - .74 * pow(k, 1.35)) + (.24 * (1. - k * .55)) * (fbm(vec2(tx * .33, float(l) * 3.1), 4) * 2. - .9) * (1.1 - .3 * k); cov = max(cov, pine(vec2(uv.x - gx, uv.y - gy + .012), (.62 + .62 * h.y) / z, i + float(l) * 13.)); }
    float fog = pow(1. - k, .78) * .90 + .03; vec3 tree = mix(vec3(.020, .055, .058), vec3(.10, .13, .10), sat(uv.y - ground)); vec3 tc = mix(tree, fogc, fog);
    c = mix(c, tc, cov); float bank = smoothstep(.40, .72, fbm(vec2(uv.x * 1.4 + float(l) * 3., uv.y * 4.6 - float(l)), 5)) * exp(-pow((uv.y - ground + .03) * 5.5, 2.)); c = mix(c, fogc * 1.02, bank * mix(.75, .34, k));
  }
  float a = atan(uv.y - sp.y, uv.x - sp.x), rays = smoothstep(.36, .80, vnoise(vec2(a * 9., 2.)) * .6 + vnoise(vec2(a * 23., 5.)) * .4); c += vec3(1., .80, .52) * rays * exp(-r * 1.25) * smoothstep(.05, .4, r) * .16;
  c = mix(c, c * c * (3. - 2. * c), .45); return sat(c);
}
