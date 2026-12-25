// Silk: three broad translucent sheets sweep along one great arc, in from the left, low through the middle, up to the upper right. LIGHT 1 is the pale morning version.
// Each sheet is real cloth: across the flow it is a curve of fixed length whose angle swings (past 90 degrees it folds over itself). A pixel finds every layer it looks
// through, sorts them by height and lights each one; a layer seen edge-on is denser, so the folds draw themselves.
#include "common.glsl"
#define SHEETS 3
#define N 176      // steps across a sheet
#define HITS 18    // layers a pixel can look through
const vec2 HUB = vec2(-.78, 2.12);   // the middle of the arc
const float ARC = 2.52;

float wave(float x) { return sin(x) + .35 * sin(x * 1.7 + 1.3); }

// the angle of the cloth at v (0..1 across) and u (along the flow)
float swing(int k, float u, float v) {
  float w = sin(PI * v), pleat = .13 * w * w * sin(21. * v - 1.3 * u + 2.1 * float(k)) * (.5 + .5 * sin(1.7 * u + 5. * v + float(k)));
  if (k == 0) return 1.22 * sin(5.0 * v + .62 * u + .2) + .33 * sin(9.0 * v - .7 * u + 2.0) + pleat;
  if (k == 1) return 1.62 * sin(5.6 * v - .50 * u + 3.0) + .45 * sin(10.5 * v + .8 * u + .6) + pleat;
  return 1.50 * sin(4.4 * v + .55 * u + 4.3) + .50 * sin(9.5 * v - .9 * u + 1.1) + pleat;
}
// length across, middle (towards the hub), height, density
vec4 body(int k, float u) {
  if (k == 0) return vec4(1.42 + .36 * u, .02 + .09 * wave(u * .8 + .3), -.62, .55);
  if (k == 1) return vec4(1.36 + .30 * u, -.02 - .10 * wave(u * .9 + 2.), 0., .85);
  return vec4(.92 + .24 * u, .06 + .15 * wave(u * .75 + 3.7), .55, .62);
}
// crisp where the sheet ends, thinner towards that hem; the middle sheet melts away where its hem starts to turn under
float hem(int k, float u, float v) {
  float melt = k == 1 ? .30 * exp(-pow((u - 1.05) * 1.25, 2.)) : 0.;
  return smoothstep(0., .010 + melt, v) * smoothstep(1., .990, v) * mix(.30, 1., smoothstep(0., .34, v) * smoothstep(1., .66, v));
}

vec3 sheetColor(int k, float u, float v, float back) {
#if LIGHT
  vec3 deep = vec3(.035, .200, .74), mid = vec3(.150, .450, .94), cyan = vec3(.200, .700, .97), vio = vec3(.420, .360, .92);
#else
  vec3 deep = vec3(.006, .040, .34), mid = vec3(.018, .170, .84), cyan = vec3(.040, .385, 1.), vio = vec3(.200, .095, .92);
#endif
  float t = v + .16 * sin(u * 1.3 + float(k) * 2.);
  vec3 c = k == 0 ? mix(deep, mid, smoothstep(.1, .9, t)) : k == 1 ? mix(mid, cyan, smoothstep(.15, .95, t)) : mix(cyan, mid, smoothstep(.2, .9, t));
  float vi = k == 0 ? smoothstep(.55, .0, t) * .8 : k == 1 ? smoothstep(.75, 1.1, t) * .5 + smoothstep(.3, -.1, t) * .5 : smoothstep(.6, 1., t) * .4;
  c = mix(c, vio, vi);
#if !LIGHT
  if (k == 2) c = mix(c, deep, smoothstep(.36, .02, t) * .7);
#endif
  return mix(c, mix(deep, vio, .35), back * .45);
}

vec3 ground(vec2 p) {
#if LIGHT
  vec3 c = mix(vec3(.800, .870, .935), vec3(.690, .790, .890), smoothstep(-.6, 1.5, p.x * .55 - p.y * .55));
  c = mix(c, vec3(.90, .94, .975), exp(-dot(p - vec2(-.5, .55), p - vec2(-.5, .55)) * .9) * .6);
  return c;
#else
  vec3 c = vec3(.0042, .0092, .0250);
  vec2 q = (p - vec2(.55, -.10)) * vec2(.75, 1.05); c += vec3(.003, .016, .062) * exp(-dot(q, q) * 1.5);
  return c;
#endif
}

vec3 scene(vec2 p) {
  vec2 h = p - HUB; float ang = atan(h.x, -h.y), y = ARC - length(h), u = ang * ARC;
  vec2 along = vec2(cos(ang), sin(ang)), in_ = vec2(-sin(ang), cos(ang));   // the frame of the flow on the screen
  float Y[SHEETS * N], Z[SHEETS * N];
  float hv[HITS], hz[HITS]; vec3 hn[HITS]; int hk[HITS]; int n = 0;
  const float du = .004;
  for (int k = 0; k < SHEETS; k++) {
    vec4 b = body(k, u), b2 = body(k, u + du);
    float st = b.x / float(N), st2 = b2.x / float(N);
    vec2 a = vec2(0.), a2 = vec2(0.), m = vec2(0.), m2 = vec2(0.);
    // where the cloth is at its middle, so that both ends hang free
    for (int i = 0; i < N / 2; i++) {
      float v = (float(i) + .5) / float(N), t = swing(k, u, v), t2 = swing(k, u + du, v);
      m += vec2(cos(t), sin(t)) * st; m2 += vec2(cos(t2), sin(t2)) * st2;
    }
    vec2 o = vec2(b.y, b.z) - m, o2 = vec2(b2.y, b2.z) - m2;
    a = o; a2 = o2;
    for (int i = 0; i < N; i++) {
      Y[k * N + i] = a.x; Z[k * N + i] = a.y;
      float v = (float(i) + .5) / float(N), t = swing(k, u, v), t2 = swing(k, u + du, v);
      vec2 e = a + vec2(cos(t), sin(t)) * st, e2 = a2 + vec2(cos(t2), sin(t2)) * st2;
      if ((a.x - y) * (e.x - y) <= 0. && n < HITS) {
        float f = sat((y - a.x) / (abs(e.x - a.x) < 1e-7 ? 1e-7 : e.x - a.x)), vv = (float(i) + f) / float(N);
        vec2 pu = (mix(a2, e2, f) - mix(a, e, f)) / du; float tt = swing(k, u, vv);
        vec2 pv = vec2(cos(tt), sin(tt));
        hv[n] = vv; hz[n] = mix(a.y, e.y, f); hk[n] = k;
        hn[n] = normalize(vec3(pu.x * pv.y - pu.y * pv.x, -pv.y, pv.x)); n++;
      }
      a = e; a2 = e2;
    }
  }
  // far to near
  for (int i = 1; i < HITS; i++) for (int j = HITS - 1; j >= i; j--) if (j < n && hz[j] < hz[j - 1]) {
    float t = hz[j]; hz[j] = hz[j - 1]; hz[j - 1] = t; t = hv[j]; hv[j] = hv[j - 1]; hv[j - 1] = t;
    vec3 w = hn[j]; hn[j] = hn[j - 1]; hn[j - 1] = w; int q = hk[j]; hk[j] = hk[j - 1]; hk[j - 1] = q;
  }
  vec3 col = ground(p);
  vec3 L = normalize(vec3(-.45, .72, .62)), H = normalize(L + vec3(0., 0., 1.));
  for (int i = -1; i < HITS; i++) {
    if (i >= n) break;
    float z = i < 0 ? -1.0 : hz[i];
    // the soft shadow of every layer above
    float sh = 0.;
    for (int j = 0; j < SHEETS * N; j += 4) {
      float dz = Z[j] - z; if (dz < .01) continue;
      float s = .035 + .26 * dz, d = (Y[j] - y - .30 * dz) / s; float e = float(j % N) / float(N);
      sh += exp(-d * d) / s * smoothstep(.01, .10, dz) * smoothstep(0., .15, e) * smoothstep(1., .85, e) / float(N) * 4.;
    }
    sh = 1. - exp(-sh * .42);
#if LIGHT
    if (i < 0) { col *= mix(vec3(1.), vec3(.56, .71, .92), sh * .62); continue; }
#else
    if (i < 0) { col *= 1. - .55 * sh; continue; }
#endif
    vec3 nn = hn[i]; float back = nn.z < 0. ? 1. : 0.; nn *= nn.z < 0. ? -1. : 1.;
    vec3 w = normalize(vec3(along * nn.x + in_ * nn.y, nn.z));
    float v = hv[i], face = max(w.z, .0);
    float dens = body(hk[i], u).w * hem(hk[i], u, v);
    float a = 1. - exp(-dens / max(face, .07));
    vec3 alb = sheetColor(hk[i], u, v, back);
    float d = dot(w, L), wrap = sat((d + .22) / 1.22), thin = pow(1. - face, 2.);
    float hl = pow(sat(dot(w, H)), 26.), hl2 = pow(sat(dot(w, H)), 140.);
#if LIGHT
    vec3 c = mix(alb * vec3(.55, .70, .94), mix(alb, vec3(1.), .42), wrap * wrap);
    c = mix(c, vec3(1.), hl * .40 + hl2 * .15);
    c = mix(c, alb * vec3(.60, .76, .97), thin * .45);
    c *= mix(vec3(1.), vec3(.58, .72, .94), sh * .6);
#else
    vec3 c = alb * (.045 + 1.0 * pow(wrap, 2.3)) + alb * thin * .32 + vec3(.12, .56, 1.) * (hl * .36 + hl2 * .22);
    c *= 1. - .72 * sh;
#endif
    col = mix(col, c, a);
  }
  return col;
}

vec3 render(vec2 frag) {
  vec3 c = vec3(0.);
  for (int i = 0; i < 4; i++) c += scene((frag + (vec2(i & 1, i >> 1) - .5) * .25 - .5 * uRes) / (.5 * uRes.y));
  c *= .25;
#if LIGHT
  return toSrgb(sat(c));
#else
  vec2 q = frag / uRes - .5; c *= 1. - .55 * smoothstep(.25, .75, length(q * vec2(1.05, 1.)));
  return aces(c * 1.22);
#endif
}
