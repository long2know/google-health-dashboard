export function Landscape() {
  return (
    <svg className="landscape" viewBox="0 0 560 450" preserveAspectRatio="xMidYMid slice" aria-hidden="true">
      <defs>
        <linearGradient id="sky" x2="0" y2="1">
          <stop stopColor="var(--sky, #bce5df)" />
          <stop offset=".6" stopColor="var(--horizon, #fff0cd)" />
        </linearGradient>
        <linearGradient id="trail" x2="0" y2="1">
          <stop stopColor="var(--path-lit, #ffdda0)" />
          <stop offset="1" stopColor="var(--path-shade, #f2ad6e)" />
        </linearGradient>
        <g id="pine">
          <path d="M-2 0v-86h4V0z" />
          <path d="M0-134l-13 54 7-4-14 43 8-6-15 31Q0-8 27-16L12-47l8 6L6-84l7 4z" />
        </g>
        <g id="sprig">
          <path d="M0 0Q6-54-16-80" fill="none" stroke="currentColor" strokeWidth="3" />
          <path fill="currentColor" d="M-11-69Q-46-78-40-103-16-96-11-69M-2-39Q-39-49-32-71-10-65-2-39M-2-54Q-5-87 14-96 23-77-2-54M1-19Q6-62 29-64 31-33 1-19" />
        </g>
      </defs>
      <path fill="url(#sky)" d="M0 0h560v450H0z" />
      <circle cx="398" cy="113" r="104" fill="var(--halo, #fff4d4)" opacity=".35" />
      <circle cx="398" cy="113" r="76" fill="var(--halo, #fff4d4)" opacity=".7" />
      <circle cx="398" cy="113" r="53" fill="var(--sun, #ffc365)" />
      <path fill="var(--cloud, #fffbed)" opacity=".95" d="M23 105q8-13 32-12 10-29 49-15 18-38 61-13 12 7 14 21 23-5 40 19zm303 32q8-15 29-12 23-35 56-1 26-6 36 13z" />
      <path fill="none" stroke="var(--birds, #2a6764)" strokeWidth="3" strokeLinecap="round" d="M232 56q10-3 17 6 4-11 16-13m25 34q6-2 11 3 1-6 11-9m-40-41q7 0 10 4 2-7 10-7" />
      <path fill="var(--ridge, #9ccbc0)" d="M0 178q56-25 134 22T276 195Q384 121 488 171L560 145v157H0z" />
      <path fill="var(--hill, #6bafa3)" d="M0 139q54 10 97 52t122 51q65 1 142-37t199-42v119H0z" />
      <path fill="#398d82" d="M0 229q72-56 160 1t206-1 194-42v132H0z" />
      <path fill="var(--lake, #aeddd1)" d="M0 269h560v89H0z" />
      <path stroke="#e8f1cf" strokeLinecap="round" strokeWidth="3" d="M64 277h86m-39 9h62m185-4h67m-107 9h54" />
      <g fill="#236e65">
        <use href="#pine" transform="translate(38 298) scale(1.42)" />
        <use href="#pine" transform="translate(81 299) scale(.97)" />
        <use href="#pine" transform="translate(113 296) scale(.66)" />
        <use href="#pine" transform="translate(465 280) scale(.72)" />
        <use href="#pine" transform="translate(504 279) scale(1.09)" />
        <use href="#pine" transform="translate(552 271) scale(1.51)" />
      </g>
      <path fill="var(--meadow, #87ba76)" d="M0 255q92 17 181 56t223-15 156-61v215H0z" />
      <path fill="url(#trail)" d="M214 300q281 14 127 58-127 36 121 92H68q-36-48 149-83t-3-67" />
      <path fill="#388c70" d="M0 275q75 1 130 56t87 36Q92 384 68 450H0zm560-13q-60 5-103 44t-116 52q30 0 78 20t141 5z" />
      <ellipse cx="271" cy="346" rx="96" ry="7" fill="#bd784c" opacity=".28" />
      <g fill="#143e44">
        <path d="M255 159q-12-13-23-5-5 4-5 18-2 19-25 14 21 18 38 4 8-5 6-20 1-8 12-5z" />
        <path d="M263 188q-29-44 8-52 30-7 28 22l-20 30z" />
        <path fill="#b86344" d="M273 161q-7-7-9 0-1 6 7 9l-8 18 19 6 4-15q12 5 13-9l4-2-5-10-2-9-17-1z" />
        <path fill="#ff7848" d="M250 155q-1-22 21-25 21-2 27 13l17 2q3 6-22 6z" />
        <path d="M247 239l35 3-16 41-25 35-35 19-6-9 22-22 13-26z" />
        <path fill="#0b5857" d="M245 231l35-1 21 46 31 56-11 6-39-46-18-20-10-7q-20-10-9-34" />
        <path fill="#fff4d9" d="M198 326l11 5-14 9-7-5zm120 7 12-8 6 11-12 6z" />
        <path d="M186 333l11 1 8 14q3 9-4 7l-21-17zm135 9 14-8 16 6q4 7-1 7h-27z" />
        <path fill="#fff4d9" d="M181 338l23 17-3 3-22-18zm142 9h29v3h-29z" />
        <path fill="#b86344" d="M304 213l17-10q3-15 10-15l-1 8q18-8 9 7l-27 20z" />
        <path fill="#fa7741" d="M238 235l15-44q4-17 24-11 17 4 12 34l-6 21q-18 11-45 0" />
        <path fill="#d95338" d="M269 192q8-2 13 8l8 10 19-6 7 16-31 10q-7 1-13-10l-9-14q-5-10 6-14" />
        <path fill="#ffc553" d="M261 191q-28-24-38 6l-7 23q-3 17 25 16z" />
        <path fill="none" stroke="#143e44" strokeWidth="4" d="M246 193q14-19 23-7m-27 41 21-9" />
      </g>
      <path fill="#165f54" d="M0 313q16-45 45-3t62 35q43-17 76 29-83 20-86 76H0zm560-9q-38-10-55 42-38-40-79 9-64-19-104 45l140 50h98z" />
      <g color="#0c4946">
        <use href="#sprig" transform="translate(62 424) rotate(18) scale(1.24)" />
        <use href="#sprig" transform="translate(490 432) rotate(34) scale(1.18)" />
        <use href="#sprig" transform="translate(456 440) rotate(-31) scale(.78)" />
      </g>
      <path fill="#0c4946" d="M0 404q51-19 81 6 21-22 64-1l-13 41H0zm560-29q-33-10-61 35-22-14-34-3t-48 3q-33-13-62 7l107 33h98z" />
      <g color="#b1d587">
        <use href="#sprig" transform="translate(114 439) rotate(37) scale(.55)" />
        <use href="#sprig" transform="translate(428 424) rotate(-25) scale(.5)" />
      </g>
      <path stroke="#ffdc8d" strokeWidth="4" strokeLinecap="round" d="M152 368l4-6m-13 8-3-5m318-24 2-6m-9 8-3-6m82 57 3-6m-10 8-1-6" />
    </svg>
  );
}
