import type { Account, Achievement, AchievementList } from "@/lib/api";

/**
 * Offline demo account. Switched on with `?demo=1` (and off with `?demo=0`),
 * remembered in localStorage. It never touches the backend: the fake account
 * is appended to the live list client-side and its actions are no-ops, so
 * every view can be seen filled without a real Steam account.
 */
export const DEMO_USERNAME = "demo_farmer";

const STORAGE_KEY = "presence_demo";

export function isDemoAccount(username: string): boolean {
  return username === DEMO_USERNAME;
}

/** Reads the flag, applying `?demo=…` first so a link can turn it on or off. */
export function demoEnabled(): boolean {
  if (typeof window === "undefined") {
    return false;
  }

  const requested = new URLSearchParams(window.location.search).get("demo");

  if (requested === "1" || requested === "0") {
    window.localStorage.setItem(STORAGE_KEY, requested);
  }

  return window.localStorage.getItem(STORAGE_KEY) === "1";
}

const MAIN_GAME = { appId: 730, name: "Counter-Strike 2", minutes: 14_820 };

const GAMES = [
  MAIN_GAME,
  { appId: 440, name: "Team Fortress 2", minutes: 6_310 },
  { appId: 570, name: "Dota 2", minutes: 2_045 },
];

/** Deterministic per-day curve, so the chart looks alive without random noise. */
function daily(): { date: string; minutes: number }[] {
  const today = new Date();

  return Array.from({ length: 14 }, (_, index) => {
    const date = new Date(today);
    date.setUTCDate(today.getUTCDate() - (13 - index));
    const weekend = date.getUTCDay() === 0 || date.getUTCDay() === 6;
    const wave = Math.round(Math.sin(index * 1.1) * 90);

    return {
      date: date.toISOString().slice(0, 10),
      minutes: Math.max(0, (weekend ? 780 : 540) + wave),
    };
  });
}

const PINNED_ACHIEVEMENT: Achievement = {
  apiName: "DEMO_PLANT",
  name: "Green thumb",
  description: "Plant 10 plants",
  icon: null,
  iconGray: null,
  hidden: false,
  unlocked: false,
  unlockedAt: null,
  globalPercent: 41.2,
  counter: { current: 3, min: 0, max: 10 },
};

const ACHIEVEMENTS: Achievement[] = [
  PINNED_ACHIEVEMENT,
  {
    apiName: "DEMO_FIRST_BLOOD",
    name: "First blood",
    description: "Win your first round",
    icon: null,
    iconGray: null,
    hidden: false,
    unlocked: true,
    unlockedAt: Math.floor(Date.now() / 1000) - 86_400 * 3,
    globalPercent: 88.4,
    counter: null,
  },
  {
    apiName: "DEMO_MARATHON",
    name: "Marathon",
    description: "Play 100 hours",
    icon: null,
    iconGray: null,
    hidden: false,
    unlocked: false,
    unlockedAt: null,
    globalPercent: 6.7,
    counter: { current: 62, min: 0, max: 100 },
  },
  {
    apiName: "DEMO_SECRET",
    name: "Well hidden",
    description: null,
    icon: null,
    iconGray: null,
    hidden: true,
    unlocked: false,
    unlockedAt: null,
    globalPercent: 1.3,
    counter: null,
  },
];

export function demoAccount(): Account {
  return {
    username: DEMO_USERNAME,
    personaName: "Demo account",
    personaState: "Online",
    appId: 730,
    extraAppIds: [440, 570],
    gameName: "Counter-Strike 2",
    hasPassword: true,
    autoStart: true,
    humanizeHours: 0,
    profile: "Nerd",
    richPresence: null,
    hasSharedSecret: true,
    hasDiscordWebhook: false,
    goalHours: 400,
    goalHoursByApp: { "730": 400, "440": 200 },
    manuallyPaused: false,
    status: "InGame",
    lastError: null,
    emulatedMinutes: MAIN_GAME.minutes,
    steamPlaytimeMinutes: 21_500,
    emulatedByGame: GAMES,
    daily: daily(),
    counters: { connects: 142, auths: 31, disconnects: 138, sessionConflicts: 4 },
    pinnedAchievement: PINNED_ACHIEVEMENT.apiName,
    achievements: {
      unlocked: ACHIEVEMENTS.filter((achievement) => achievement.unlocked).length,
      total: ACHIEVEMENTS.length,
      pinned: PINNED_ACHIEVEMENT,
    },
    // Shows the "needs attention" path without touching a real account.
    tokenState: "expiring",
    tokenExpiresAt: Math.floor(Date.now() / 1000) + 86_400 * 4,
    customGameTitle: null,
    health: { walletCents: 1234, walletCurrency: "EUR", vacBannedApps: [], isLimited: false },
    farmCards: false,
    cardDrops: null,
  };
}

export function demoAchievements(): AchievementList {
  return {
    ready: true,
    connected: true,
    pinnedAchievement: PINNED_ACHIEVEMENT.apiName,
    achievements: ACHIEVEMENTS,
  };
}
