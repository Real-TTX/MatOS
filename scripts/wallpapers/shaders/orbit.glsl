// The default wallpaper: the planet of the logo, near and large at the lower right, its rings seen at a flat angle, a moon, the night (or the morning) around it.
// LIGHT 1 is the picture of the light theme. Light is computed: a day side, a soft terminator, an atmosphere, the shadow of the planet on the rings and of the rings on it.
#include "common.glsl"
const vec3 SUN = normalize(vec3(-.80, .46, -.02));
const vec3 C = vec3(0.);
const float R = 1.;

vec3 palette(float t) {   // the bands of the planet, from the violet of the logo to rose and sand
  vec3 a = vec3(.070, .030, .290), b = vec3(.230, .085, .620), c = vec3(.520, .260, .860), d = vec3(.900, .560, .800), e = vec3(.985, .800, .760);
  t = sat(t); return t < .3 ? mix(a, b, t / .3) : t < .58 ? mix(b, c, (t - .3) / .28) : t < .82 ? mix(c, d, (t - .58) / .24) : mix(d, e, (t - .82) / .18);
}
float ringDensity(float r) {
  if (r < 1.32 || r > 2.32) return 0.;
  float x = (r - 1.32), n = .5 + .5 * sin(x * 46. + 5. * vnoise(vec2(x * 9., 3.)));
  float fine = vnoise(vec2(r * 95., 1.)) * .55 + vnoise(vec2(r * 260., 7.)) * .45;
  float d = mix(.35, 1., n) * mix(.45, 1., fine);
  d *= smoothstep(1.32, 1.42, r) * (1. - smoothstep(2.20, 2.32, r));
  d *= 1. - .93 * smoothstep(1.905, 1.915, r) * (1. - smoothstep(1.955, 1.968, r));   // the gap
  d *= mix(.32, 1., smoothstep(1.50, 1.58, r));
  return d;
}
vec2 sphere(vec3 ro, vec3 rd, vec3 c, float r) { vec3 o = ro - c; float b = dot(o, rd), h = b * b - dot(o, o) + r * r; if (h < 0.) return vec2(-1.); h = sqrt(h); return vec2(-b - h, -b + h); }

vec3 stars(vec3 d, float dens) {
  vec3 col = vec3(0.);
  for (int l = 0; l < 4; l++) {
    float s = 90. + float(l) * 95.; vec3 p = d * s, i = floor(p); vec3 h = hash33(i + float(l) * 31.);
    vec3 q = i + .25 + .5 * h; float r = length(p - q); float m = pow(hash13(i + 5.7), 62. - dens * 14.) * 9.;
    vec3 tint = mix(vec3(.62, .72, 1.), vec3(1., .84, .72), hash13(i + 9.1));
    col += tint * m * exp(-r * r * (150. - 20. * float(l)));
  }
  return col;
}
vec3 sky(vec3 d) {
  vec3 q = d * 1.7 + vec3(3.1, .4, 1.7);
  float w = gfbm(q * 1.3, 5), a = fbm(q * 1.5 + vec3(w * 1.2, -w, w * .7), 7), b = fbm(q * 2.6 - vec3(w * 1.6), 7);
  float band = exp(-pow((dot(d, normalize(vec3(.36, .88, .18))) - .10) * 2.3, 2.));
#if LIGHT
  float y = d.y * .5 + .5;
  vec3 col = mix(vec3(.96, .74, .72), vec3(.52, .56, .92), smoothstep(.22, .72, y));
  col = mix(col, vec3(1., .90, .82), exp(-pow((y - .37) * 6., 2.)) * .75);
  col = mix(col, vec3(1., .95, .96), smoothstep(.44, .78, a) * .62);
  col = mix(col, vec3(.62, .52, .90), smoothstep(.50, .80, b) * .28);
  col += stars(d, 0.) * .5 * smoothstep(.5, .8, y);
  return col;
#else
  vec3 col = vec3(.0032, .0036, .012) + vec3(.010, .006, .034) * a;
  float cloud = smoothstep(.36, .82, a) * band, fil = smoothstep(.40, .80, b) * band;
  col += vec3(.085, .026, .230) * cloud * .62 + vec3(.300, .060, .230) * fil * cloud * .75 + vec3(.010, .050, .150) * smoothstep(.38, .75, b) * .20;
  col *= mix(1., .28, smoothstep(.46, .66, fbm(q * 3.4 + 9. + w, 6)) * band);   // dust in front
  col += stars(d, band) * (1.15 - .5 * cloud) * 1.3;
  return col;
#endif
}
vec3 render(vec2 frag) {
  vec2 uv = (frag - .5 * uRes) / (.5 * uRes.y);
  vec3 ro = vec3(-1.9, .74, 4.9), ta = vec3(-1.02, .50, 0.);
  vec3 rd = ray(uv, ro, ta, 3.05, .30);
  vec3 col = sky(rd);
  // the moon, far behind on the left
  vec3 mc = vec3(-2.62, 1.16, -1.2); float mr = .120; vec2 m = sphere(ro, rd, mc, mr);
  if (m.x > 0.) {
    vec3 p = ro + rd * m.x, n = (p - mc) / mr; float h = gfbm(n * 3.2, 6);
    vec3 e = vec3(.015, 0, 0); vec3 g = vec3(gfbm((n + e.xyy) * 3.2, 6) - h, gfbm((n + e.yxy) * 3.2, 6) - h, gfbm((n + e.yyx) * 3.2, 6) - h) / .015;
    float cr = 0.; for (int i = 0; i < 26; i++) { vec3 c = normalize(hash33(vec3(float(i), 3., 7.)) * 2. - 1.); float s = .06 + .2 * pow(hash11(float(i) + .5), 3.), r = length(n - c) / s; cr += (smoothstep(1.25, 1., r) - 1.5 * smoothstep(1., .55, r)) * .11; }
    vec3 nn = normalize(n - .10 * (g - dot(g, n) * n)); float d = sat(dot(nn, SUN) * 1.15);
    vec3 alb = mix(vec3(.34, .30, .42), vec3(.72, .66, .76), smoothstep(-.35, .4, h)) * (1. + cr);
    float edge = smoothstep(0., .10, dot(n, -rd));
#if LIGHT
    col = mix(col, mix(vec3(.60, .54, .84), alb * 1.25 + .10, d), edge * .92);
#else
    col = mix(col, alb * d * 1.15 + vec3(.010, .008, .025), edge);
#endif
  }
  vec3 up = normalize(vec3(.10, 1., .16));   // the axis of the rings and the bands
  float tr = -dot(ro, up) / dot(rd, up); vec3 rp = ro + rd * tr; float rr = length(rp);
  vec2 s = sphere(ro, rd, C, R);
  float mu = 0.;
  vec3 surf = vec3(0.); float cover = 0.;
  if (s.x > 0.) {
    vec3 n = ro + rd * s.x; float lat = dot(n, up);
    vec3 t = normalize(cross(up, vec3(0., 0., 1.))), b = cross(up, t); float lon = atan(dot(n, b), dot(n, t));
    vec3 q = vec3(cos(lon) * 1.2, lat * 5.5, sin(lon) * 1.2);
    float tb = gfbm(q * vec3(1.6, .9, 1.6), 5), w = lat * 7.4 + tb * .52 + .16 * gfbm(vec3(q.x * 5., lat * 34., q.z * 5.) + tb * 2., 4);
    float bands = .5 + .28 * sin(w * 2.1) + .17 * sin(w * 4.7 + 1.3) + .10 * sin(w * 11.3 + .4) + .10 * (vnoise(vec3(q.x * 2.4 + tb * 3., lat * 60., q.z * 2.4)) - .5);
    vec3 alb = palette(.12 + bands * .80); alb *= mix(1., .62, smoothstep(.55, 1., abs(lat)));
    // an oval storm in a band
    vec2 st = vec2((lon + 1.55) * 2.4, (lat + .30) * 8.); float sr = length(st + .05 * vec2(gnoise(n * 9.), gnoise(n * 9. + 4.))); alb = mix(alb, vec3(.80, .38, .62), smoothstep(.34, .10, sr) * .45);
    float d = dot(n, SUN); mu = sat(dot(n, -rd));
    // the shadow of the rings on the planet
    float sh = 1.; float ts = -dot(n, up) / dot(SUN, up); if (ts > 0.) sh = 1. - .82 * ringDensity(length(n + SUN * ts));
    float day = smoothstep(-.10, .55, d) * (.35 + .65 * sat(d + .15)) * sh;
#if LIGHT
    surf = mix(vec3(.30, .20, .62), vec3(1.), .0) * 0. + mix(mix(alb, vec3(.52, .40, .80), .45) * vec3(.62, .58, .92) + vec3(.10, .08, .20), mix(alb, vec3(.80, .66, .92), .42) * 1.12 + .10, day);
    surf += vec3(.78, .68, .80) * pow(1. - mu, 3.) * (.35 + .45 * sat(d + .3));
#else
    surf = alb * alb * day * 1.05 + alb * day * .16 + alb * vec3(.012, .008, .035);
    surf += vec3(.40, .36, 1.) * pow(1. - mu, 3.) * smoothstep(-.30, .50, d) * .85;                        // the air at the edge
    surf += vec3(1., .42, .52) * exp(-pow((d - .04) * 6., 2.)) * .05;                                       // dusk at the terminator
#endif
    cover = 1.;
    float px = 2.2 / uRes.y; cover = smoothstep(0., px * 5., mu);
  }
  // the halo outside the edge
  float b = dot(-ro, rd); float dist = length(ro + rd * b) - R; vec3 near = normalize(ro + rd * b);
  if (dist > 0.) {
    float lit = smoothstep(-.35, .7, dot(near, SUN));
#if LIGHT
    col += vec3(.24, .18, .20) * exp(-dist * 12.) * lit;
#else
    col += (vec3(.34, .30, 1.) * exp(-dist * 34.) * .55 + vec3(.20, .12, .62) * exp(-dist * 7.) * .16) * lit;
#endif
  }
  col = mix(col, surf, cover);
  // the rings, in front of the planet or behind it
  float dens = tr > 0. ? ringDensity(rr) : 0.;
  if (dens > 0. && (s.x < 0. || tr < s.x || cover < .01)) {
    vec2 ps = sphere(rp, SUN, C, R); float shade = ps.y > 0. && ps.x > -1. ? 0. : 1.;
    float md = length(cross(rp, SUN)); if (dot(rp, SUN) < 0.) shade = smoothstep(.965, 1.045, md); else shade = 1.;
    float g = vnoise(vec2(rr * 30., 2.)); vec3 rc = mix(vec3(.30, .16, .62), vec3(.92, .66, .72), sat(.15 + .9 * g * smoothstep(1.35, 2.1, rr)));
    float fwd = .72 + .5 * pow(sat(dot(rd, SUN) * .5 + .5), 2.);
#if LIGHT
    vec3 c = mix(rc * vec3(.50, .44, .80), rc * 1.18 + .10, shade); float a = dens * .90;
#else
    vec3 c = rc * (shade * .52 * fwd + .008); float a = dens * .94;
#endif
    col = mix(col, c, a);
  }
#if LIGHT
  col = pow(max(col, 0.), vec3(1.)); col = mix(col, vec3(1.), .03);
  return sat(col);
#else
  // a wide glow where the light comes from, and a darker lower left so that the icons stay readable
  col += vec3(.055, .030, .130) * exp(-length(uv - vec2(-2.0, 1.25)) * 1.25);
  return aces(col * 1.12);
#endif
}
