// What the wallpapers share: hashes without sin (the same on every GPU), value and gradient noise, fbm, rotation, tone mapping.
#define PI 3.14159265359
#define TAU 6.28318530718
#define sat(x) clamp(x, 0., 1.)

float hash11(float p) { p = fract(p * .1031); p *= p + 33.33; p *= p + p; return fract(p); }
float hash12(vec2 p) { vec3 q = fract(vec3(p.xyx) * .1031); q += dot(q, q.yzx + 33.33); return fract((q.x + q.y) * q.z); }
float hash13(vec3 p) { p = fract(p * .1031); p += dot(p, p.zyx + 31.32); return fract((p.x + p.y) * p.z); }
vec2 hash21(float p) { vec3 q = fract(vec3(p) * vec3(.1031, .1030, .0973)); q += dot(q, q.yzx + 33.33); return fract((q.xx + q.yz) * q.zy); }
vec2 hash22(vec2 p) { vec3 q = fract(vec3(p.xyx) * vec3(.1031, .1030, .0973)); q += dot(q, q.yzx + 33.33); return fract((q.xx + q.yz) * q.zy); }
vec3 hash32(vec2 p) { vec3 q = fract(vec3(p.xyx) * vec3(.1031, .1030, .0973)); q += dot(q, q.yxz + 33.33); return fract((q.xxy + q.yzz) * q.zyx); }
vec3 hash33(vec3 p) { p = fract(p * vec3(.1031, .1030, .0973)); p += dot(p, p.yxz + 33.33); return fract((p.xxy + p.yxx) * p.zyx); }

mat2 rot(float a) { float c = cos(a), s = sin(a); return mat2(c, -s, s, c); }

// value noise 0..1
float vnoise(vec2 p) { vec2 i = floor(p), f = fract(p); f = f * f * f * (f * (f * 6. - 15.) + 10.); return mix(mix(hash12(i), hash12(i + vec2(1, 0)), f.x), mix(hash12(i + vec2(0, 1)), hash12(i + 1.), f.x), f.y); }
float vnoise(vec3 p) {
  vec3 i = floor(p), f = fract(p); f = f * f * f * (f * (f * 6. - 15.) + 10.);
  return mix(mix(mix(hash13(i), hash13(i + vec3(1, 0, 0)), f.x), mix(hash13(i + vec3(0, 1, 0)), hash13(i + vec3(1, 1, 0)), f.x), f.y),
             mix(mix(hash13(i + vec3(0, 0, 1)), hash13(i + vec3(1, 0, 1)), f.x), mix(hash13(i + vec3(0, 1, 1)), hash13(i + 1.), f.x), f.y), f.z);
}
// gradient noise about -1..1
float gnoise(vec3 p) {
  vec3 i = floor(p), f = fract(p), u = f * f * f * (f * (f * 6. - 15.) + 10.);
  #define G(o) dot(hash33(i + o) * 2. - 1., f - o)
  return 1.4 * mix(mix(mix(G(vec3(0, 0, 0)), G(vec3(1, 0, 0)), u.x), mix(G(vec3(0, 1, 0)), G(vec3(1, 1, 0)), u.x), u.y),
                   mix(mix(G(vec3(0, 0, 1)), G(vec3(1, 0, 1)), u.x), mix(G(vec3(0, 1, 1)), G(vec3(1, 1, 1)), u.x), u.y), u.z);
  #undef G
}
float fbm(vec2 p, int oct) { float a = .5, s = 0.; mat2 m = mat2(1.6, 1.2, -1.2, 1.6); for (int i = 0; i < oct; i++) { s += a * vnoise(p); p = m * p + 17.3; a *= .5; } return s; }
float fbm(vec3 p, int oct) { float a = .5, s = 0.; for (int i = 0; i < oct; i++) { s += a * vnoise(p); p = p * 2.03 + 17.3; p.xy *= rot(.6); p.yz *= rot(.9); a *= .5; } return s; }
float gfbm(vec3 p, int oct) { float a = .5, s = 0.; for (int i = 0; i < oct; i++) { s += a * gnoise(p); p = p * 2.03 + 17.3; p.xy *= rot(.6); p.yz *= rot(.9); a *= .5; } return s; }

vec3 toSrgb(vec3 c) { return mix(c * 12.92, 1.055 * pow(max(c, 0.), vec3(1. / 2.4)) - .055, step(.0031308, c)); }
vec3 toLinear(vec3 c) { return mix(c / 12.92, pow((c + .055) / 1.055, vec3(2.4)), step(.04045, c)); }
// the ACES curve (Narkowicz) from linear light to the screen
vec3 aces(vec3 x) { return toSrgb(sat((x * (2.51 * x + .03)) / (x * (2.43 * x + .59) + .14))); }
// the softer AgX-like curve: colours of bright light go to white instead of clipping
vec3 soft(vec3 x) { x = max(x, 0.); float l = dot(x, vec3(.2126, .7152, .0722)); vec3 t = x / (1. + x); return toSrgb(sat(mix(x / (1. + l), t, t))); }
// a camera: the ray of a pixel (uv from -aspect..aspect, -1..1) from ro looking at ta with the focal length f
vec3 ray(vec2 uv, vec3 ro, vec3 ta, float f, float roll) { vec3 w = normalize(ta - ro), u = normalize(cross(w, vec3(sin(roll), cos(roll), 0.))), v = cross(u, w); return normalize(uv.x * u + uv.y * v + f * w); }
