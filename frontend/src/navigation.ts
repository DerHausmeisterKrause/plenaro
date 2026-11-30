import {
  BookOpenText, CalendarDays, ChartNoAxesCombined,
  LayoutDashboard, Settings2, Sparkles, Ticket, ShieldCheck,
  type LucideIcon,
} from 'lucide-react';

export type ModuleKey =
  | 'today' | 'week' | 'ticketsystem'
  | 'wiki' | 'ai' | 'reports' | 'settings' | 'anonymizer';

export type NavigationEntry = {
  key: ModuleKey;
  label: string;
  path: string;
  icon: LucideIcon;
  phase: number;
  description: string;
};

export const navigation: NavigationEntry[] = [
  { key: 'today', label: 'Arbeitsplatz', path: '/workspace', icon: LayoutDashboard, phase: 6, description: 'Tagesagenda, Tickets und eigene Aufgaben an einem Ort.' },
  { key: 'week', label: 'Wochenplanung', path: '/week', icon: CalendarDays, phase: 5, description: 'Wochentermine, Segmente und verfügbare Zeiträume.' },
  { key: 'ticketsystem', label: 'Ticketsystem', path: '/ticket-system', icon: Ticket, phase: 6, description: 'Die Znuny-Weboberfläche im geschützten Plenaro-Webzugang.' },
  { key: 'wiki', label: 'Wissensdatenbank', path: '/wiki', icon: BookOpenText, phase: 7, description: 'Wiki-Inhalte und angebundene Wissensquellen durchsuchen.' },
  { key: 'ai', label: 'KI-Assistent', path: '/ai', icon: Sparkles, phase: 7, description: 'Aufgaben und Wissen mit KI-Unterstützung bearbeiten.' },
  { key: 'anonymizer', label: 'Anonymisierung', path: '/anonymizer', icon: ShieldCheck, phase: 7, description: 'Texte vor KI-Nutzung lokal pseudonymisieren und anschließend wiederherstellen.' },
  { key: 'reports', label: 'Berichte', path: '/reports', icon: ChartNoAxesCombined, phase: 5, description: 'Aufgabenzeiten und Monatsberichte auswerten und exportieren.' },
  { key: 'settings', label: 'Einstellungen', path: '/settings', icon: Settings2, phase: 3, description: 'Benutzer, Integrationen und persönliche Einstellungen.' },
];

export const moduleIcons: Record<ModuleKey, LucideIcon> = {
  today: LayoutDashboard,
  week: CalendarDays,
  ticketsystem: Ticket,
  wiki: BookOpenText,
  ai: Sparkles,
  reports: ChartNoAxesCombined,
  anonymizer: ShieldCheck,
  settings: Settings2,
};
