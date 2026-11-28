/** "3d 04:05:06" style duration since an ISO timestamp. */
export function formatSince(isoUtc: string, now: number): string {
  const totalSeconds = Math.max(0, Math.floor((now - Date.parse(isoUtc)) / 1000))
  const days = Math.floor(totalSeconds / 86_400)
  const hours = Math.floor(totalSeconds / 3600) % 24
  const minutes = Math.floor(totalSeconds / 60) % 60
  const seconds = totalSeconds % 60
  const clock = [hours, minutes, seconds].map(part => String(part).padStart(2, '0')).join(':')
  return days > 0 ? `${days}d ${clock}` : clock
}

const dateTime = new Intl.DateTimeFormat(undefined, { dateStyle: 'short', timeStyle: 'medium' })

export const formatDateTime = (isoUtc: string) => dateTime.format(new Date(isoUtc))

const relative = new Intl.RelativeTimeFormat(undefined, { numeric: 'auto' })

/** "5 minutes ago" style time since an ISO timestamp. */
export function formatAgo(isoUtc: string, now: number): string {
  const seconds = Math.round((Date.parse(isoUtc) - now) / 1000)
  const steps: [Intl.RelativeTimeFormatUnit, number][] = [['year', 31_536_000], ['month', 2_592_000], ['week', 604_800], ['day', 86_400], ['hour', 3600], ['minute', 60]]
  for (const [unit, length] of steps) {
    if (Math.abs(seconds) >= length)
      return relative.format(Math.trunc(seconds / length), unit)
  }
  return relative.format(seconds, 'second')
}
