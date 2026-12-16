const artLogo="<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"64\" height=\"64\" viewBox=\"0 0 64 64\"><defs><linearGradient id=\"hp\" x2=\".4\" y2=\"1\"><stop stop-color=\"#397966\"/><stop offset=\"1\" stop-color=\"#143831\"/></linearGradient></defs><rect width=\"64\" height=\"64\" rx=\"17\" fill=\"url(#hp)\"/><path d=\"M18 17V47M18 36H25C33 36 31 28 39 28H46V47\" fill=\"none\" stroke=\"#fffdf1\" stroke-width=\"9\" stroke-linecap=\"round\" stroke-linejoin=\"round\"/><circle cx=\"46\" cy=\"15\" r=\"5.5\" fill=\"#bbf09c\"/></svg>"
const paths={
power:'M12 2v10M6.6 5.2a9 9 0 1 0 10.8 0',arrow:'M9 6l6 6-6 6',down:'M12 3v17M5 13l7 7 7-7',up:'M12 21V4m-7 7 7-7 7 7',lock:'M6 10h12q2 0 2 2v7q0 2-2 2H6q-2 0-2-2v-7q0-2 2-2M8 10V7a4 4 0 1 1 8 0v3m-4 4v3',swap:'M3 7h17l-4-4M21 17H4l4 4',home:'M3 10l9-7 9 7v9q0 2-2 2H5q-2 0-2-2zM10 16h4',route:'M3 17a3 3 0 1 0 6 0a3 3 0 1 0-6 0m12-10a3 3 0 1 0 6 0a3 3 0 1 0-6 0M6 14V9q0-2 2-2h7M9 17h10',gear:'M3 7h3m6 0h9M3 17h9m6 0h3M6 7a3 3 0 1 0 6 0a3 3 0 1 0-6 0M12 17a3 3 0 1 0 6 0a3 3 0 1 0-6 0',chart:'M4 19v-6m8 6V4m8 15V9',pulse:'M2 12h5l3-9 4 18 3-9h5',layers:'M3 8l9-5 9 5-9 5zM3 12l9 5 9-5M3 16l9 5 9-5',refresh:'M3 11a9 9 0 0 1 17-3M20 3v6h-6M21 13a9 9 0 0 1-17 3M4 21v-6h6',globe:'M22 12a10 10 0 1 1-20 0 10 10 0 1 1 20 0M2 12h20M12 2c-6 5-6 15 0 20 6-5 6-15 0-20',close:'M6 6l12 12M18 6 6 18',dots:'M5 12h.01M12 12h.01M19 12h.01',check:'M4 12l5 5L20 6',clock:'M21 12a9 9 0 1 1-18 0a9 9 0 1 1 18 0M12 7v5l3 2',wifi:'M2 9q10-9 20 0M5 13q7-6 14 0M9 17q3-3 6 0M12 20h.01'}

const artIcon=(name,n=18)=>`<svg width="${n}" height="${n}" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="${name==='dots'?3:1.9}" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="${paths[name]}"/></svg>`

function planet(){return `<svg class="planet scene" data-area="orbit" viewBox="0 0 320 240" aria-hidden="true"><defs>
<radialGradient id="p" cx=".32" cy=".18" r=".8"><stop stop-color="#fff3b7"/><stop offset=".4" stop-color="#ffc256"/><stop offset=".75" stop-color="#ff9443"/><stop offset=".94" stop-color="#f97839"/><stop offset="1" stop-color="#ff9c57"/></radialGradient>
<radialGradient id="m" cx=".25" cy=".18" r=".89"><stop stop-color="#fcf5ff"/><stop offset=".35" stop-color="#cfbdff"/><stop offset=".85" stop-color="#8e76ed"/><stop offset="1" stop-color="#bfa7fd"/></radialGradient>
<linearGradient id="r" x2="0" y2="1"><stop stop-color="#fff"/><stop offset=".65" stop-color="#fff5ee"/><stop offset="1" stop-color="#ffdfc3"/></linearGradient>
<filter id="sd" x="-60%" y="-60%" width="230%" height="240%"><feDropShadow dx="1" dy="10" stdDeviation="7" flood-color="#c2522d" flood-opacity=".25"/></filter>
</defs><g transform="rotate(-24 157 119)" filter="url(#sd)">
<ellipse cx="157" cy="119" rx="139" ry="34" fill="none" stroke="#fff2dc" stroke-width="14"/>
<circle cx="157" cy="119" r="84" fill="url(#p)"/>
<path d="M74 149Q152 178 239 146" fill="none" stroke="#da5c2c" opacity=".24" stroke-width="13"/>
<path d="M18 119a139 34 0 0 0 278 0" fill="none" stroke="url(#r)" stroke-width="15" stroke-linecap="round"/>
<path d="M18 119a139 34 0 0 0 278 0" fill="none" stroke="#fff" stroke-width="4" opacity=".6"/>
</g><g filter="url(#sd)"><circle cx="59" cy="67" r="19" fill="url(#m)"/><circle cx="252" cy="182" r="13" fill="url(#m)"/><circle cx="269" cy="134" r="6" fill="url(#p)"/><path fill="white" d="M238 11q3 16 16 18-14 3-16 17-2-14-16-17 14-2 16-18M90 190q2 13 13 15-11 2-13 15-2-13-13-15 11-2 13-15"/></g></svg>`}
