// The Earth from orbit at the edge of night: seas that mirror the sun, land by height and latitude, clouds with shadows, lights of the cities, the thin blue air.
#include "common.glsl"
const vec3 SUN = normalize(vec3(-.55, .52, .10));
float land(vec3 n) { vec3 w = vec3(gfbm(n * 1.6 + 2., 4), gfbm(n * 1.6 + 8., 4), gfbm(n * 1.6 + 15., 4)); return gfbm(n * 1.45 + w * .55 + vec3(4.3, 1.2, 7.7), 9) + .02; }
float clouds(vec3 n) { vec3 q = n * 2.2; float w = gfbm(q + 4., 5); vec3 s = q * vec3(1., 2.1, 1.) + vec3(w * 1.7, w * .7, -w * 1.5); return smoothstep(.45, .78, fbm(s * 1.35 + 5., 8) + .16 * gfbm(q * .8 + 21., 3)); }
vec3 stars(vec3 d) { vec3 c = vec3(0.); for (int l = 0; l < 3; l++) { vec3 p = d * (150. + 110. * float(l)), i = floor(p); vec3 h = hash33(i); float r = length(p - i - .25 - .5 * h); c += mix(vec3(.65, .78, 1.), vec3(1., .86, .72), h.x) * pow(hash13(i + 4.4), 60.) * 6. * exp(-r * r * 140.); } return c; }
vec3 render(vec2 frag) {
  vec2 uv = (frag - .5 * uRes) / (.5 * uRes.y); vec3 ro = vec3(0., 0., 2.05), rd = ray(uv, ro, vec3(-.30, .98, 0.), 1.55, -.32);
  float b = dot(ro, rd), h = b * b - dot(ro, ro) + 1.; vec3 near = ro - rd * b; float dist = length(near) - 1.; vec3 c = stars(rd) + vec3(.002, .003, .008);
  if (h > 0. && b < 0.) {
    vec3 n = ro + rd * (-b - sqrt(h)); float hl = land(n), nl = dot(n, SUN), mu = sat(dot(n, -rd)); vec3 e = vec3(.0025, 0, 0), g = vec3(land(n + e.xyy), land(n + e.yxy), land(n + e.yyx)) - hl; g /= .0025; vec3 nn = normalize(n - .045 * (g - dot(g, n) * n) * step(0., hl));
    float day = smoothstep(-.06, .28, nl), lat = abs(n.y) + .10 * gfbm(n * 5., 4), dry = fbm(n * 3.1 + 30., 5);
    vec3 sea = mix(vec3(.004, .020, .060), vec3(.012, .11, .16), smoothstep(-.13, .0, hl)), veg = mix(vec3(.030, .070, .022), vec3(.36, .25, .13), smoothstep(.40, .62, dry + .15 * (1. - lat))); veg = mix(veg, vec3(.20, .16, .12), smoothstep(.12, .30, hl)); veg = mix(veg, vec3(.85, .89, .95), smoothstep(.80, .92, lat + hl * .3));
    float isl = smoothstep(-.004, .006, hl); vec3 alb = mix(sea, veg, isl); float cl = clouds(n), cs = clouds(normalize(n + SUN * .012));
    vec3 lit = alb * (sat(dot(nn, SUN)) * 2.6 * (1. - .6 * cs)) * vec3(1., .95, .88); lit += (1. - isl) * vec3(1., .82, .60) * pow(sat(dot(reflect(rd, normalize(n + (hash33(n * 700.) - .5) * .02)), SUN)), 26.) * .85 * (1. - cl);
    float cd = clouds(normalize(n + SUN * .006)); lit = mix(lit, vec3(1.) * sat(nl * 1.15 + .04) * 2.1 * (1. - .42 * cd * cl), cl * .94); c = lit * day; c += vec3(1., .36, .14) * exp(-pow((nl - .035) * 13., 2.)) * (.10 + .30 * cl);
    float city = pow(vnoise(n * 62.), 5.) * pow(vnoise(n * 340.), 3.) * smoothstep(.44, .66, fbm(n * 6. + 3., 5)) * isl; c += vec3(1., .62, .26) * city * 26. * smoothstep(.02, -.14, nl) * (1. - cl * .8);
    c += vec3(.16, .40, 1.) * pow(1. - mu, 2.6) * smoothstep(-.12, .40, nl) * 1.15 + vec3(.05, .13, .34) * day * .16;
  } else if (dist > 0.) { float lit = smoothstep(-.22, .45, dot(normalize(near), SUN)); c += (vec3(.20, .48, 1.) * exp(-dist * 62.) * 1.1 + vec3(.08, .22, .75) * exp(-dist * 17.) * .20) * lit; }
  return aces(c * 1.05);
}
