export function formatHours(minutes: number): string {
  const hours = minutes / 60;
  if (hours === 0) {
    return "0 h";
  }
  if (hours < 10) {
    return `${hours.toFixed(1)} h`;
  }
  return `${Math.round(hours)} h`;
}
