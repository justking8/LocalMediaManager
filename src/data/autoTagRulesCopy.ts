export interface AutoTagRuleCardSpec {
  id: 'subtitle' | 'cracked' | 'uncensored' | 'censored'
  title: string
  category: string
  tone: 'primary' | 'secondary' | 'warning' | 'success'
  highlightedToken?: string
  tokens: string[]
  description: string
  hasDetailAction?: boolean
}

export interface AutoTagDetailSection {
  id: string
  title: string
  tone: 'primary' | 'secondary' | 'warning' | 'success'
  points: string[]
}

/**
 * Single source of truth for custom-tag auto-detection rules, shared between
 * AutoTagBackfillDialog.tsx and Built-in Feature Guide (featureGuideData.ts).
 */
export const AUTO_TAG_DIALOG_SUBTITLE =
  '扫描影片文件名后缀、外挂/托管字幕与高置信商业发行信息，自动补全以下自定义标签（绝不读取网站同步标签 Genres）：'

export const AUTO_TAG_RULE_CARDS: AutoTagRuleCardSpec[] = [
  {
    id: 'subtitle',
    title: '字幕',
    category: '其他',
    tone: 'primary',
    tokens: ['-C', '-CH', '-CHS', '-SUB', '中字', '外挂 .srt/.ass'],
    description: '文件名含中文字幕后缀，或检测到同目录 / 托管 / 网盘外挂字幕时标记为「字幕」。',
  },
  {
    id: 'cracked',
    title: 'AI-破解',
    category: '马赛克',
    tone: 'secondary',
    highlightedToken: '_restored',
    tokens: ['-LTX', '-UMR', '-PJ', '破解', '去码'],
    description: 'AI 去码、修复或破解版文件名标记为「AI-破解」。',
  },
  {
    id: 'uncensored',
    title: '无码',
    category: '马赛克',
    tone: 'warning',
    tokens: ['-U', '-UC', '-UN', '-LEAK', 'FC2', '流出'],
    description: '固有无码厂牌或文件名带无码 / 流出特征时标记为「无码」；-UC / -CU 同时标记「无码 + 字幕」。',
  },
  {
    id: 'censored',
    title: '有码',
    category: '马赛克',
    tone: 'success',
    tokens: ['有码', '骑兵', 'DMM/主流商业厂牌'],
    description: '显式后缀或标准库命中日本主流商业有码厂牌/番号时标记；未知厂牌留空不猜，绝不与无码/破解重复。',
    hasDetailAction: true,
  },
]

export const AUTO_TAG_DETAIL_SECTIONS: AutoTagDetailSection[] = [
  {
    id: 'censored-commercial',
    title: '1.「有码」如何高置信判定（只判确定的，冷门不乱猜）',
    tone: 'success',
    points: [
      '显式文件名 / 文件夹特征：包含「有码」「骑兵」「CENSORED」时直接标记为「有码」。',
      '高置信日本商业有码体系（仅限标准媒体库，排除普通 / 文件夹 / 院线 / 公开库）：命中主流商业有码番号前缀（如 S1 的 SSIS/SONE、MOODYZ 的 MIDV/MIDE、IdeaPocket 的 IPX/IPZZ、Madonna 的 JUQ/JUL、Prestige 的 ABP/ABW、SOD 的 STARS/SDDE、Attackers、Faleno、E-BODY、kawaii*、Fitch、PREMIUM、Wanz、本中、DAS、溜池ゴロー、妄想族等），或已刮削影片的厂牌 / 外部来源命中 DMM / FANZA / MGS 与主流商业有码厂牌白名单时，自动标记为「有码」。',
      '不确定一律留空：未命中的冷门/独立厂牌、未刮削影片、欧美/国产与普通/文件夹库绝不默认猜成「有码」；同时绝不读取网站同步标签（Genres）避免被站点分类污染。',
    ],
  },
  {
    id: 'mutex-priority',
    title: '2. 互斥保护与优先级（和文件名相背绝不重复打标）',
    tone: 'warning',
    points: [
      '优先级顺序：原生无码（14 个固有无码厂牌：FC2 / 1PONDO / CARIB / HEYZO / TOKYO-HOT 等）与文件名无码后缀（-U / -UC / -UN / -LEAK / 无修正 / 流出）及 AI-破解后缀（_restored / -LTX / -UMR / -PJ / 破解 / 去码）永远高于「有码」判定。',
      '同一部影片只要文件名、文件夹或已有自定义标签表明是「无码」或「AI-破解」，系统绝不会再重复打上「有码」。',
      '同片多文件各自独立判定版本（如同时存有 SSIS-001.mp4 与 SSIS-001-U.mp4 时，文件级版本互不串味，影片级标签也不会重复叠标「有码」）。',
    ],
  },
  {
    id: 'user-override',
    title: '3. 用户手工修改绝对优先（改了就认，永不打回）',
    tone: 'primary',
    points: [
      '手动删除记入纠错记忆：你手动移除某部影片的「有码 / 无码 / AI-破解 / 字幕」后，该项会写入排除记忆，后续扫描、同步或再次点补全都不会重复打回。',
      '手动改标立即生效并服从：如果你手动给商业番号片贴了「无码 / 无修正 / 破解」，系统绝对服从你的手工标注，不会再补打「有码」。',
      '手动贴的「有码」受保护：用户手动编辑过标签的影片，升级自动清理不会误删你的手工标注。',
    ],
  },
  {
    id: 'subtitle-closure',
    title: '4. 字幕识别与全链路闭环',
    tone: 'secondary',
    points: [
      '自动识别文件名后缀（-C / -CH / -CHS / -SUB / 中字）以及同目录外挂字幕、软件托管字幕与网盘字幕；带 -C 等后缀的影片在详情页自动激活「自带字幕 · 文件名识别」，仍可随时手动搜索下载或上传外挂字幕。',
      '在线下载或手动上传托管字幕后会即时补打「字幕」标签；删光托管字幕且无其他字幕依据时会自动摘除「字幕」标签。',
    ],
  },
]

export const AUTO_TAG_GUIDE_STEPS: string[] = [
  '点击单个分类标题折叠/展开，或点顶栏「全部折叠 / 全部展开」。',
  '点击顶栏「补全自定义标签」按文件名后缀（-C / -U / _restored / -LTX 等）、外挂/托管/网盘字幕及标准库高置信日本商业有码厂牌/番号（DMM / FANZA / S1 / MOODYZ / IdeaPocket / Madonna / Prestige 等）自动打标；点弹窗「有码」卡片右上角彩色「说明」可随时查看完整判定与互斥规则。',
  '严格互斥且绝对尊重手改：文件名或手工标了无码/AI-破解绝不重复打「有码」；手动删除过的标签进入纠错记忆永不打回；冷门未知厂牌与普通/文件夹库留空不猜，且绝不读取网站同步标签（Genres）。',
]

export const AUTO_TAG_GUIDE_FAQS: Array<{ q: string; a: string }> = [
  {
    q: '为什么有的标准库影片自动标了「有码」，有的却没标？',
    a: '软件仅对文件名显式标注或命中日本主流商业有码厂牌/番号前缀及 DMM/FANZA 来源的标准库影片自动标「有码」；未知或冷门厂牌一律留空不猜，避免把无码或非商业影片误判成有码。',
  },
  {
    q: '如果商业番号其实是流出无码（或我手动删掉了「有码」），会不会又被自动打回来？',
    a: '不会。文件名带 -U/-UC/-LTX/流出/破解 或你手工贴了无码/破解时优先级最高，绝不重复打「有码」；你手动删掉的标签也会进入纠错记忆，后续扫描和补全都会自动跳过。',
  },
]
