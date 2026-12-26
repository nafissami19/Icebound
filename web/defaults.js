// Every setting the app has, with its starting value.
export const DEFAULTS = {
  // Look
  theme: 'white',          // white | glacier | dusk | night | auto
  customIce: false,
  iceColor: '#2f86b5',
  // Ice
  iceFor: 'all',           // all | folders
  icePad: 10,              // extra pixels around each icon
  roughness: 0.5,
  cracks: 0.5,
  frost: 0.5,
  growSeconds: 2.5,
  meltSeconds: 5,
  // Snowfall
  snow: true,
  snowAmount: 0.45,
  snowSize: 0.45,
  snowSpeed: 0.4,
  wind: 0.2,               // -1 .. 1
  flakes: 'mixed',         // mixed | soft | crystal
  blizzard: false,
  // Text
  textOn: true,
  text: 'Let it snow',
  subText: '',
  clock: false,
  date: false,
  hour24: false,
  countdown: false,
  countdownDate: `${new Date().getFullYear() + 1}-01-01`,
  countdownName: 'New Year',
  textStyle: 'carved',     // carved | ice | plain
  font: 'Segoe UI',
  bold: true,
  textSize: 170,
  textX: 0.5,
  textY: 0.45,
  // Mouse
  trail: true,
  trailSize: 26,
  trailSeconds: 14,
  // App
  fps: 60,
  detail: 1,
  pauseCovered: true,
};

export function withDefaults(saved) {
  const out = { ...DEFAULTS };
  for (const k of Object.keys(DEFAULTS)) {
    if (saved && typeof saved[k] === typeof DEFAULTS[k]) out[k] = saved[k];
  }
  return out;
}
