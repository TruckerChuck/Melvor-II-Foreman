/** The time some hours after from, as you would say it then: "4:59 AM", "4:59 AM tomorrow", "Monday 11:46 AM". */
export function clock(hours: number, from: number): string {
  const d = new Date(from + hours * 3_600_000);
  const time = d.toLocaleTimeString([], { hour: "numeric", minute: "2-digit" });
  const days = Math.round((new Date(d).setHours(0, 0, 0, 0) - new Date(from).setHours(0, 0, 0, 0)) / 86_400_000);
  return days === 0 ? time : days === 1 ? `${time} tomorrow` : days < 7 ? `${d.toLocaleDateString([], { weekday: "long" })} ${time}` : d.toLocaleDateString([], { month: "short", day: "numeric" });
}
