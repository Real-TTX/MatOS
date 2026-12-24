// Northern lights over a frozen lake: curtains sampled in many heights above the ground, mountains as black ridges with snow, everything mirrored in the ice.
#include "common.glsl"
float ridge(vec2 p) { return 1. - abs(2. * vnoise(p) - 1.); }
float curtain(vec2 p) { vec2 w = vec2(fbm(p * .55 + 3., 4), fbm(p * .55 + 9., 4)) - .5; p += w * 3.4; float a = pow(ridge(p * vec2(.52, .20) + 4.), 9.), b = pow(ridge(p * vec2(.36, .30) * rot(.5) + 21.), 13.); return a * 1.2 + b; }
vec3 lights(vec3 d, float j) {
  if (d.y < .01) return vec3(0.); vec3 s = vec3(0.); float avg = 0.;
  for (int i = 0; i < 64; i++) {
    float k = (float(i) + j) / 64., h = 1. + k * k * 1.9; vec2 p = d.xz / (d.y + .06) * h * 1.25; float c = curtain(p); avg = mix(avg, c, .42);
    vec3 col = mix(vec3(.05, 1., .42), mix(vec3(.10, .55, .95), vec3(.72, .16, .85), smoothstep(.35, .85, k)), smoothstep(.10, .55, k));
    s += col * avg * exp(-k * 3.4) * smoothstep(0., .05, k);
  }
  return s / 64. * 5.2 * smoothstep(.02, .20, d.y);
}
vec3 stars(vec3 d) { vec3 c = vec3(0.); for (int l = 0; l < 3; l++) { vec3 p = d * (130. + 90. * float(l)), i = floor(p); vec3 h = hash33(i); float r = length(p - i - .25 - .5 * h); c += mix(vec3(.65, .78, 1.), vec3(1., .88, .74), h.x) * pow(hash13(i + 4.4), 46.) * 5. * exp(-r * r * 130.); } return c; }
vec3 sky(vec3 d, float j) { float y = max(d.y, 0.); return mix(vec3(.010, .034, .052), vec3(.0020, .0036, .013), pow(y, .42)) + stars(d) * smoothstep(0., .2, y) + lights(d, j); }
float hills(float x, float k) { return (.055 + .035 * k) + (.17 - .035 * k) * pow(fbm(vec2(x * (1.1 + k * .7) + k * 13.7, k * 5.), 7), 1.4) * (1.1 + .5 * sin(x * .9 + k * 2.)); }
vec3 scene(vec3 d, float j) {
  float x = atan(d.x, d.z) * 1.6, y = d.y / length(d.xz); vec3 c = sky(d, j);
  for (int i = 2; i >= 0; i--) { float k = float(i), h = hills(x, k) - .035; if (y < h) { float e = hills(x + .004, k) - h - .035, snow = smoothstep(.42, .72, fbm(vec2(x * 24. + k * 7., y * 46.), 5) + e * 26. + (y - h) * 1.2 + .10); c = mix(vec3(.0035, .008, .013), vec3(.030, .075, .080), snow) * (1. + k * .8) + vec3(.004, .020, .020) * k; c = mix(c, vec3(.012, .05, .05), exp(-y * 46.) * .6); } }
  return c;
}
vec3 render(vec2 frag) {
  vec2 uv = (frag - .5 * uRes) / (.5 * uRes.y); vec3 rd = normalize(vec3(uv.x, uv.y + .50, 1.35)); float j = hash12(frag + uSeed * 3.1); vec3 c;
  if (rd.y > 0.) c = scene(rd, j);
  else {
    float t = .5 / -rd.y; vec2 p = rd.xz * t; float n = fbm(p * 1.7, 6), cr = min(abs(fbm(p * .9 + 7., 6) - .47), abs(fbm(p * 1.3 + 31., 6) - .49)), crack = smoothstep(.010, .0, cr) * smoothstep(9., 1., t);
    vec3 nn = normalize(vec3((vnoise(p * 9.) - .5) * .045 + (hash12(frag + uSeed) - .5) * .05 * n, 1., (vnoise(p * 9. + 5.) - .5) * .10 + (hash12(frag + uSeed + 7.) - .5) * .16 * n));
    vec3 r = reflect(rd, nn); r.y = abs(r.y); float fr = .16 + .84 * pow(1. - sat(-rd.y), 4.); vec3 m = scene(r, j); float snow = smoothstep(.50, .66, n);
    c = m * fr * mix(.80, .42, snow) + vec3(.004, .020, .026) + vec3(.030, .070, .072) * snow * .55 + vec3(.05, .13, .13) * crack * .55;
  }
  return aces(c * 1.35);
}
