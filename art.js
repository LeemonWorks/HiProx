const artLogo="<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"64\" height=\"64\" viewBox=\"0 0 64 64\"><defs><linearGradient id=\"hp\" x2=\".4\" y2=\"1\"><stop stop-color=\"#397966\"/><stop offset=\"1\" stop-color=\"#143831\"/></linearGradient></defs><rect width=\"64\" height=\"64\" rx=\"17\" fill=\"url(#hp)\"/><path d=\"M18 17V47M18 36H25C33 36 31 28 39 28H46V47\" fill=\"none\" stroke=\"#fffdf1\" stroke-width=\"9\" stroke-linecap=\"round\" stroke-linejoin=\"round\"/><circle cx=\"46\" cy=\"15\" r=\"5.5\" fill=\"#bbf09c\"/></svg>"
const paths={
power:'M12 2v10M6.6 5.2a9 9 0 1 0 10.8 0',arrow:'M9 6l6 6-6 6',down:'M12 3v17M5 13l7 7 7-7',up:'M12 21V4m-7 7 7-7 7 7',lock:'M6 10h12q2 0 2 2v7q0 2-2 2H6q-2 0-2-2v-7q0-2 2-2M8 10V7a4 4 0 1 1 8 0v3m-4 4v3',swap:'M3 7h17l-4-4M21 17H4l4 4',home:'M3 10l9-7 9 7v9q0 2-2 2H5q-2 0-2-2zM10 16h4',route:'M3 17a3 3 0 1 0 6 0a3 3 0 1 0-6 0m12-10a3 3 0 1 0 6 0a3 3 0 1 0-6 0M6 14V9q0-2 2-2h7M9 17h10',gear:'M3 7h3m6 0h9M3 17h9m6 0h3M6 7a3 3 0 1 0 6 0a3 3 0 1 0-6 0M12 17a3 3 0 1 0 6 0a3 3 0 1 0-6 0',chart:'M4 19v-6m8 6V4m8 15V9',pulse:'M2 12h5l3-9 4 18 3-9h5',layers:'M3 8l9-5 9 5-9 5zM3 12l9 5 9-5M3 16l9 5 9-5',refresh:'M3 11a9 9 0 0 1 17-3M20 3v6h-6M21 13a9 9 0 0 1-17 3M4 21v-6h6',globe:'M22 12a10 10 0 1 1-20 0 10 10 0 1 1 20 0M2 12h20M12 2c-6 5-6 15 0 20 6-5 6-15 0-20',close:'M6 6l12 12M18 6 6 18',dots:'M5 12h.01M12 12h.01M19 12h.01',check:'M4 12l5 5L20 6',clock:'M21 12a9 9 0 1 1-18 0a9 9 0 1 1 18 0M12 7v5l3 2',wifi:'M2 9q10-9 20 0M5 13q7-6 14 0M9 17q3-3 6 0M12 20h.01'}

const artIcon=(name,n=18)=>`<svg width="${n}" height="${n}" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="${name==='dots'?3:1.75}" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="${paths[name]}"/></svg>`

function planet(){return `<svg class="planet scene" data-area="orbit" viewBox="0 0 320 240" aria-hidden="true">
<g transform="rotate(-24 157 119)" stroke="var(--accent)" stroke-width="1.5" fill="none">
  <ellipse cx="157" cy="119" rx="137" ry="35" opacity=".25"/>
  <circle cx="157" cy="119" r="76" fill="var(--accent-soft)" stroke-opacity=".35"/>
  <ellipse cx="157" cy="119" rx="37" ry="76" opacity=".22"/>
  <path d="M81 119h152M99 72q58 23 116 0M99 166q58-23 116 0" opacity=".22"/>
  <path d="M20 119a137 35 0 0 0 274 0" opacity=".65"/>
  <circle cx="246" cy="145" r="5" fill="var(--accent)"/>
</g>
<circle cx="269" cy="53" r="10" fill="var(--accent-soft)" stroke="var(--accent)" stroke-opacity=".35"/>
<circle cx="66" cy="176" r="4" fill="var(--accent)" opacity=".45"/>
</svg>`}
