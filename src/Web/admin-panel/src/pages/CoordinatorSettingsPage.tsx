import {
  ActionIcon,
  Alert,
  Badge,
  Button,
  Checkbox,
  Group,
  Modal,
  NumberInput,
  PasswordInput,
  SegmentedControl,
  SimpleGrid,
  Stack,
  Switch,
  Table,
  TagsInput,
  Text,
  Textarea,
  TextInput,
  Title,
  Tooltip,
} from '@mantine/core'
import { useReducedMotion } from '@mantine/hooks'
import { createContext, useContext, useEffect, useState, type ReactNode } from 'react'
import { useBlocker, useParams } from 'react-router'
import {
  ApiError,
  checkProxy,
  isConflict,
  isNotFound,
  type CoordinatorSettings,
  type CoordinatorSettingsDefaults,
  type ProxyCheck,
  type ProxyRoute,
  type ProxyService,
  type PushTransport,
  type RateLimitSettings,
  type SfuNode,
  type UpdateCoordinatorSettings,
} from '../api/client'
import {
  useCoordinator,
  useCoordinatorSettings,
  useCertificate,
  useCoordinatorSettingsDefaults,
  useSfuNodes,
  useWebClient,
  useUpdateCoordinatorSettings,
} from '../api/hooks'
import { NodeAddress } from '../components/InfrastructureCells'
import { CertificateSection } from '../components/CertificateSection'
import { PanelIcon, type IconName } from '../components/PanelIcon'
import { QueryState } from '../components/QueryState'
import { SfuNodeStatusBadge } from '../components/SfuNodeStatusBadge'
import { StateBadge } from '../components/StateBadge'

const megabyte = 1024 * 1024

type PasswordMode = 'keep' | 'set' | 'remove'

/** The request groups of the rate limits, in the order they are shown. */
const rateGroups = [
  { key: 'global', label: 'All requests', description: 'Every request of one connection also counts here' },
  { key: 'authenticationPerIp', label: 'Logins', description: 'Per IP address, over all its connections' },
  { key: 'sessionManagement', label: 'Session management', description: 'Creating, deleting and configuring sessions' },
  { key: 'sessionLayout', label: 'Session layout', description: 'Categories and the order of sessions' },
  { key: 'sessionMedia', label: 'Session media', description: 'Joining, voice, video and screen share' },
  { key: 'microphoneMute', label: 'Mute', description: 'Muting the microphone or the sound' },
  { key: 'inboundResume', label: 'Inbound resume', description: 'Resuming received streams after a reconnect' },
  { key: 'moderation', label: 'Moderation', description: 'Approving, kicking and banning users, roles' },
  { key: 'chatWrite', label: 'Chat writes', description: 'Sending, editing and deleting messages, push replies' },
  { key: 'chatRead', label: 'Chat reads', description: 'History and read marks' },
  { key: 'pushRegistration', label: 'Push registration', description: 'Registering devices for notifications' },
  { key: 'mediaToken', label: 'Media tokens', description: 'Tokens for uploading and downloading files' },
  { key: 'query', label: 'Other requests', description: 'Every request of no other group' },
  { key: 'heartbeat', label: 'Heartbeat', description: 'Keep-alive pings of the client' },
] as const

type RateGroup = (typeof rateGroups)[number]['key']

/** The services that can go through the proxy, in the order they are shown, with the form field of each route. */
const proxyServices = [
  { service: 'LinkPreviews', field: 'routeLinkPreviews', label: 'Link previews', description: 'Pages and images fetched for previews of links in messages', transport: null },
  { service: 'PushFcm', field: 'routePushFcm', label: 'Push notifications to FCM', description: 'Sent straight to Firebase Cloud Messaging', transport: 'Fcm' },
  { service: 'PushRelay', field: 'routePushRelay', label: 'Push notifications to the relay', description: 'Sent to the push relay, which passes them to FCM', transport: 'Relay' },
] as const satisfies readonly { service: ProxyService, field: keyof Form, label: string, description: string, transport: PushTransport | null }[]

const proxyRoutes: { value: ProxyRoute, label: string }[] = [
  { value: 'Off', label: 'Straight' },
  { value: 'Fallback', label: 'When unreachable' },
  { value: 'Always', label: 'Always' },
]

const defaultProxyPort = 1080

interface RateForm {
  count: number | string
  periodSeconds: number | string
}

/** What the form edits: the settings with every field present, and media sizes in megabytes. */
interface Form {
  name: string
  ip: string
  port: number | string
  publicHost: string
  passwordMode: PasswordMode
  newPassword: string
  maxOnlineUsers: number | string
  maxUsers: number | string
  maxBots: number | string
  motdEnabled: boolean
  motdText: string
  allowedIps: string[]
  heartbeatInterval: number | string
  heartbeatTimeout: number | string
  maxFileSizeMb: number | string
  storageQuotaMb: number | string
  imageMaxSide: number | string
  imageQuality: number | string
  allowOriginalImages: boolean
  videoMaxSide: number | string
  allowOriginalVideos: boolean
  maxUnattachedUploads: number | string
  unattachedLifetimeHours: number | string
  tokenLifetimeMinutes: number | string
  rates: Record<RateGroup, RateForm>
  maxRejectionsPerWindow: number | string
  rejectionWindowSeconds: number | string
  maxConnectionsPerIp: number | string
  sfuNodeIds: string[]
  linkPreviewsEnabled: boolean
  webClientEnabled: boolean
  proxyHost: string
  proxyPort: number | string
  proxyUsername: string
  proxyPasswordMode: PasswordMode
  proxyNewPassword: string
  proxyRemoteDns: boolean
  routeLinkPreviews: ProxyRoute
  routePushFcm: ProxyRoute
  routePushRelay: ProxyRoute
}

function toForm(settings: CoordinatorSettings): Form {
  return {
    name: settings.name,
    ip: settings.ip,
    port: settings.port,
    publicHost: settings.publicHost ?? '',
    passwordMode: 'keep',
    newPassword: '',
    maxOnlineUsers: settings.maxOnlineUsers,
    maxUsers: settings.maxUsers,
    maxBots: settings.maxBots ?? 0,
    motdEnabled: settings.motd.isEnabled ?? false,
    motdText: settings.motd.text ?? '',
    allowedIps: settings.accessList.allowedIps ?? [],
    heartbeatInterval: settings.heartbeat.intervalSeconds ?? '',
    heartbeatTimeout: settings.heartbeat.timeoutSeconds ?? '',
    maxFileSizeMb: Math.round((settings.media.maxFileSizeBytes ?? 0) / megabyte),
    storageQuotaMb: Math.round((settings.media.storageQuotaBytes ?? 0) / megabyte),
    imageMaxSide: settings.media.imageMaxSide ?? '',
    imageQuality: settings.media.imageQuality ?? '',
    allowOriginalImages: settings.media.allowOriginalImages ?? true,
    videoMaxSide: settings.media.videoMaxSide ?? '',
    allowOriginalVideos: settings.media.allowOriginalVideos ?? true,
    maxUnattachedUploads: settings.uploads.maxUnattachedPerUser ?? '',
    unattachedLifetimeHours: settings.uploads.unattachedLifetimeHours ?? '',
    tokenLifetimeMinutes: settings.uploads.tokenLifetimeMinutes ?? '',
    rates: Object.fromEntries(rateGroups.map(({ key }) => [key, {
      count: settings.rateLimits[key].count ?? '',
      periodSeconds: settings.rateLimits[key].periodSeconds ?? '',
    }])) as Record<RateGroup, RateForm>,
    maxRejectionsPerWindow: settings.rateLimits.maxRejectionsPerWindow ?? '',
    rejectionWindowSeconds: settings.rateLimits.rejectionWindowSeconds ?? '',
    maxConnectionsPerIp: settings.rateLimits.maxConnectionsPerIp ?? '',
    sfuNodeIds: settings.sfuNodeIds.map(String),
    linkPreviewsEnabled: settings.areLinkPreviewsEnabled ?? true,
    webClientEnabled: settings.isWebClientEnabled ?? false,
    proxyHost: settings.proxy?.host ?? '',
    proxyPort: settings.proxy?.host ? settings.proxy.port : defaultProxyPort,
    proxyUsername: settings.proxy?.username ?? '',
    proxyPasswordMode: 'keep',
    proxyNewPassword: '',
    proxyRemoteDns: settings.proxy?.remoteDns ?? false,
    routeLinkPreviews: settings.proxy?.linkPreviews ?? 'Off',
    routePushFcm: settings.proxy?.pushFcm ?? 'Off',
    routePushRelay: settings.proxy?.pushRelay ?? 'Off',
  }
}

/** The proxy of the form as the server takes it, for saving or for a try. */
function toProxy(form: Form) {
  const host = form.proxyHost.trim()
  return {
    host: host === '' ? null : host,
    port: host === '' ? 0 : toNumber(form.proxyPort),
    username: toOptionalText(form.proxyUsername),
    newPassword: form.proxyPasswordMode === 'set' ? form.proxyNewPassword : null,
    removePassword: form.proxyPasswordMode === 'remove',
    remoteDns: form.proxyRemoteDns,
    linkPreviews: form.routeLinkPreviews,
    pushFcm: form.routePushFcm,
    pushRelay: form.routePushRelay,
  }
}

// Empty number inputs are sent as 0 and rejected by the server with a message for the field
const toNumber = (value: number | string) => (typeof value === 'number' ? value : Number(value) || 0)
const toOptionalText = (value: string) => (value.trim() === '' ? null : value.trim())

function toUpdate(form: Form, expectedRevision: number): UpdateCoordinatorSettings {
  return {
    expectedRevision,
    name: form.name.trim(),
    ip: form.ip.trim(),
    port: toNumber(form.port),
    publicHost: form.publicHost.trim(),
    newPassword: form.passwordMode === 'set' ? form.newPassword : null,
    removePassword: form.passwordMode === 'remove',
    maxOnlineUsers: toNumber(form.maxOnlineUsers),
    maxUsers: toNumber(form.maxUsers),
    maxBots: toNumber(form.maxBots),
    motd: { isEnabled: form.motdEnabled, text: toOptionalText(form.motdText) },
    accessList: { allowedIps: form.allowedIps },
    heartbeat: { intervalSeconds: toNumber(form.heartbeatInterval), timeoutSeconds: toNumber(form.heartbeatTimeout) },
    media: {
      maxFileSizeBytes: toNumber(form.maxFileSizeMb) * megabyte,
      storageQuotaBytes: toNumber(form.storageQuotaMb) * megabyte,
      imageMaxSide: toNumber(form.imageMaxSide),
      imageQuality: toNumber(form.imageQuality),
      allowOriginalImages: form.allowOriginalImages,
      videoMaxSide: toNumber(form.videoMaxSide),
      allowOriginalVideos: form.allowOriginalVideos,
    },
    uploads: {
      maxUnattachedPerUser: toNumber(form.maxUnattachedUploads),
      unattachedLifetimeHours: toNumber(form.unattachedLifetimeHours),
      tokenLifetimeMinutes: toNumber(form.tokenLifetimeMinutes),
    },
    rateLimits: {
      ...Object.fromEntries(rateGroups.map(({ key }) => [key, {
        count: toNumber(form.rates[key].count),
        periodSeconds: toNumber(form.rates[key].periodSeconds),
      }])) as Pick<RateLimitSettings, RateGroup>,
      maxRejectionsPerWindow: toNumber(form.maxRejectionsPerWindow),
      rejectionWindowSeconds: toNumber(form.rejectionWindowSeconds),
      maxConnectionsPerIp: toNumber(form.maxConnectionsPerIp),
    },
    sfuNodeIds: form.sfuNodeIds.map(Number),
    areLinkPreviewsEnabled: form.linkPreviewsEnabled,
    isWebClientEnabled: form.webClientEnabled,
    proxy: toProxy(form),
  }
}

export function CoordinatorSettingsPage() {
  const { id = '' } = useParams()
  const settings = useCoordinatorSettings(id)

  if (isNotFound(settings.error))
    return <Alert color="yellow" title="Coordinator not found">There is no coordinator with this id.</Alert>

  return (
    <QueryState query={settings}>
      {/* Keyed by the coordinator only: newer settings reach a form being edited without wiping it */}
      {data => <SettingsForm key={id} id={id} saved={data} />}
    </QueryState>
  )
}

type SectionId = 'general' | 'users' | 'media' | 'network' | 'proxy' | 'sfu'

/** The sections of the page, in the order they are shown. */
const sections: { id: SectionId, label: string, icon: IconName, description: string }[] = [
  { id: 'general', label: 'General', icon: 'settings', description: 'The name, the addresses it listens on and is reached by, the message of the day and the browser client.' },
  { id: 'users', label: 'Users & access', icon: 'users', description: 'How many may connect and register, and who may connect at all.' },
  { id: 'media', label: 'Media & uploads', icon: 'image', description: 'File sizes, storage, how clients compress images and videos, unsent uploads.' },
  { id: 'network', label: 'Network', icon: 'network', description: 'Keep-alive checks and how many requests one client may send.' },
  { id: 'proxy', label: 'Proxy', icon: 'globe', description: 'A SOCKS5 proxy for link previews and push notifications.' },
  { id: 'sfu', label: 'SFU nodes', icon: 'nodes', description: 'The nodes voice sessions of this coordinator run on.' },
]

const sectionOfField: Record<keyof Form, SectionId> = {
  name: 'general', ip: 'general', port: 'general', publicHost: 'general', motdEnabled: 'general', motdText: 'general',
  webClientEnabled: 'general',
  maxOnlineUsers: 'users', maxUsers: 'users', maxBots: 'users', passwordMode: 'users', newPassword: 'users',
  allowedIps: 'users',
  maxFileSizeMb: 'media', storageQuotaMb: 'media', imageMaxSide: 'media', imageQuality: 'media',
  allowOriginalImages: 'media', videoMaxSide: 'media', allowOriginalVideos: 'media', maxUnattachedUploads: 'media',
  unattachedLifetimeHours: 'media', tokenLifetimeMinutes: 'media',
  heartbeatInterval: 'network', heartbeatTimeout: 'network', rates: 'network', maxRejectionsPerWindow: 'network',
  rejectionWindowSeconds: 'network', maxConnectionsPerIp: 'network',
  linkPreviewsEnabled: 'proxy', proxyHost: 'proxy', proxyPort: 'proxy', proxyUsername: 'proxy',
  proxyPasswordMode: 'proxy', proxyNewPassword: 'proxy', proxyRemoteDns: 'proxy', routeLinkPreviews: 'proxy',
  routePushFcm: 'proxy', routePushRelay: 'proxy',
  sfuNodeIds: 'sfu',
}

/** The section a validation error of the server belongs to, by the C# name of its field. */
function sectionOfError(field: string): SectionId | null {
  const name = field.toLowerCase()
  if (/^(name|ip|port|motd)\b/.test(name)) return 'general'
  if (/^(maxonlineusers|maxusers|maxbots|newpassword|removepassword|accesslist)\b/.test(name)) return 'users'
  if (/^(media|uploads)\b/.test(name)) return 'media'
  if (/^(heartbeat|ratelimits)\b/.test(name)) return 'network'
  if (/^(proxy|arelinkpreviewsenabled)\b/.test(name)) return 'proxy'
  if (/^sfunodeids\b/.test(name)) return 'sfu'
  return null
}

const same = (a: unknown, b: unknown) => JSON.stringify(a) === JSON.stringify(b)

/** The fields a section resets to, from the values a new coordinator starts with. */
function defaultsOf(section: 'media' | 'network', defaults: CoordinatorSettingsDefaults): Partial<Form> {
  if (section === 'media')
    return {
      maxFileSizeMb: Math.round((defaults.media.maxFileSizeBytes ?? 0) / megabyte),
      storageQuotaMb: Math.round((defaults.media.storageQuotaBytes ?? 0) / megabyte),
      imageMaxSide: defaults.media.imageMaxSide ?? '',
      imageQuality: defaults.media.imageQuality ?? '',
      allowOriginalImages: defaults.media.allowOriginalImages ?? true,
      videoMaxSide: defaults.media.videoMaxSide ?? '',
      allowOriginalVideos: defaults.media.allowOriginalVideos ?? true,
      maxUnattachedUploads: defaults.uploads.maxUnattachedPerUser ?? '',
      unattachedLifetimeHours: defaults.uploads.unattachedLifetimeHours ?? '',
      tokenLifetimeMinutes: defaults.uploads.tokenLifetimeMinutes ?? '',
    }

  return {
    heartbeatInterval: defaults.heartbeat.intervalSeconds ?? '',
    heartbeatTimeout: defaults.heartbeat.timeoutSeconds ?? '',
    rates: Object.fromEntries(rateGroups.map(({ key }) => [key, {
      count: defaults.rateLimits[key].count ?? '',
      periodSeconds: defaults.rateLimits[key].periodSeconds ?? '',
    }])) as Record<RateGroup, RateForm>,
    maxRejectionsPerWindow: defaults.rateLimits.maxRejectionsPerWindow ?? '',
    rejectionWindowSeconds: defaults.rateLimits.rejectionWindowSeconds ?? '',
    maxConnectionsPerIp: defaults.rateLimits.maxConnectionsPerIp ?? '',
  }
}

const numberFormat = new Intl.NumberFormat(undefined, { maximumFractionDigits: 1 })

/** "≈ 2 GB" for sizes of a gigabyte and more. */
function sizeHint(megabytes: number | string): string | undefined {
  const value = toNumber(megabytes)
  if (value >= 1024 * 1024) return `≈ ${numberFormat.format(value / 1024 / 1024)} TB`
  if (value >= 1024) return `≈ ${numberFormat.format(value / 1024)} GB`
  return undefined
}

/** "≈ 1 day" for durations of a day and more. */
function hoursHint(hours: number | string): string | undefined {
  const value = toNumber(hours)
  return value >= 24 ? `≈ ${numberFormat.format(value / 24)} ${value === 24 ? 'day' : 'days'}` : undefined
}

function rateHint(rate: RateForm): string {
  const count = toNumber(rate.count)
  const period = toNumber(rate.periodSeconds)
  if (count <= 0 || period <= 0) return '—'
  const perSecond = count / period
  return perSecond >= 1 ? `≈ ${numberFormat.format(perSecond)} / s` : `≈ ${numberFormat.format(perSecond * 60)} / min`
}

const SearchContext = createContext('')

/** Whether the search of the page leaves a row with these texts shown. */
function useMatches(...texts: (string | undefined)[]) {
  const query = useContext(SearchContext)
  return query === '' || texts.some(text => text?.toLowerCase().includes(query))
}

const Unit = ({ children }: { children: string }) => <span className="input-unit">{children}</span>

/** Highlights the section the reader is in while the page scrolls. */
function useActiveSection(): [SectionId, (id: SectionId) => void] {
  const [active, setActive] = useState<SectionId>(sections[0].id)
  useEffect(() => {
    const observer = new IntersectionObserver(entries => {
      const top = entries
        .filter(entry => entry.isIntersecting)
        .sort((a, b) => a.boundingClientRect.top - b.boundingClientRect.top)[0]
      if (top)
        setActive(top.target.id.replace('settings-', '') as SectionId)
    }, { rootMargin: '-20% 0px -65% 0px' })
    for (const section of sections) {
      const element = document.getElementById(`settings-${section.id}`)
      if (element)
        observer.observe(element)
    }
    return () => observer.disconnect()
  }, [])
  return [active, setActive]
}

/**
 * Edits the settings it started from, `base`. Newer settings saved elsewhere (another panel, a client) replace an
 * untouched form at once; a form with edits keeps them and offers to load the newer values instead.
 */
function SettingsForm({ id, saved: latest }: { id: string, saved: CoordinatorSettings }) {
  const [base, setBase] = useState(latest)
  const [form, setForm] = useState(() => toForm(latest))
  const [justSaved, setJustSaved] = useState(false)
  const [confirmingRestart, setConfirmingRestart] = useState(false)
  const [search, setSearch] = useState('')
  const [active, setActive] = useActiveSection()
  const reducedMotion = useReducedMotion()
  const update = useUpdateCoordinatorSettings(id)
  const sfuNodes = useSfuNodes()
  const defaults = useCoordinatorSettingsDefaults()
  const coordinator = useCoordinator(id).data?.summary
  const onlineCount = coordinator?.connectedUsersCount

  const set = <K extends keyof Form>(key: K) => (value: Form[K]) => {
    setForm(current => ({ ...current, [key]: value }))
    setJustSaved(false)
  }
  const setRate = (group: RateGroup, part: keyof RateForm) => (value: number | string) => {
    setForm(current => ({ ...current, rates: { ...current.rates, [group]: { ...current.rates[group], [part]: value } } }))
    setJustSaved(false)
  }
  const patch = (values: Partial<Form>) => {
    setForm(current => ({ ...current, ...values }))
    setJustSaved(false)
  }

  const initial = toForm(base)
  const isDirty = !same(form, initial)
  const changedElsewhere = latest.revision !== base.revision
  const startOver = (settings: CoordinatorSettings) => {
    setBase(settings)
    setForm(toForm(settings))
  }
  if (changedElsewhere && !isDirty)
    startOver(latest)

  const saved = base
  const movesEndpoint = form.ip.trim() !== saved.ip || toNumber(form.port) !== saved.port
  const errors = update.error instanceof ApiError ? update.error.errors : {}
  const errorSections = new Set(Object.keys(errors).map(sectionOfError).filter(section => section !== null))
  const fieldErrors = new FieldErrors(errors)
  // Taken here: the picker renders inside a query state, after the leftover errors are collected
  const sfuNodesError = fieldErrors.take('SfuNodeIds')
  // Taken here too: the proxy section renders as a child, after the leftover errors are collected
  const proxyErrors: ProxyErrors = {
    host: fieldErrors.take('Proxy.Host'),
    port: fieldErrors.take('Proxy.Port'),
    username: fieldErrors.take('Proxy.Username'),
    newPassword: fieldErrors.take('Proxy.NewPassword'),
    routes: Object.fromEntries(proxyServices.map(({ service }) => [service, fieldErrors.take(`Proxy.${service}`)])),
  }

  // What changed, field by field; every rate group counts as one change
  const changed = (...keys: (keyof Form)[]) => keys.some(key => !same(form[key], initial[key]))
  const revert = (...keys: (keyof Form)[]) => () => patch(Object.fromEntries(keys.map(key => [key, initial[key]])))
  const changedRates = rateGroups.filter(({ key }) => !same(form.rates[key], initial.rates[key])).map(({ key }) => key)
  const changesBySection = (Object.keys(form) as (keyof Form)[]).reduce<Partial<Record<SectionId, number>>>((counts, key) => {
    const count = key === 'rates' ? changedRates.length : changed(key) ? 1 : 0
    if (count > 0)
      counts[sectionOfField[key]] = (counts[sectionOfField[key]] ?? 0) + count
    return counts
  }, {})
  const changeCount = Object.values(changesBySection).reduce((sum, count) => sum + count, 0)

  const resetSection = (section: 'media' | 'network') => {
    if (defaults.data)
      patch(defaultsOf(section, defaults.data))
  }
  const isDefault = (section: 'media' | 'network') => {
    if (!defaults.data) return true
    const values = defaultsOf(section, defaults.data)
    return (Object.keys(values) as (keyof Form)[]).every(key => same(form[key], values[key]))
  }

  // Unsaved edits are not lost by leaving the page or closing the tab unasked
  const blocker = useBlocker(({ currentLocation, nextLocation }) =>
    isDirty && !update.isPending && currentLocation.pathname !== nextLocation.pathname)
  useEffect(() => {
    if (!isDirty) return
    const warn = (event: BeforeUnloadEvent) => event.preventDefault()
    window.addEventListener('beforeunload', warn)
    return () => window.removeEventListener('beforeunload', warn)
  }, [isDirty])

  const save = () => {
    update.mutate(toUpdate(form, base.revision), {
      onSuccess: settings => {
        startOver(settings)
        setJustSaved(true)
      },
    })
  }

  const loadLatest = () => {
    startOver(latest)
    update.reset()
  }

  const jump = (section: SectionId) => {
    document.getElementById(`settings-${section}`)?.scrollIntoView({ behavior: reducedMotion ? 'auto' : 'smooth', block: 'start' })
    setActive(section)
  }

  const query = search.trim().toLowerCase()
  const section = (sectionId: SectionId) => sections.find(item => item.id === sectionId)!
  const resetButton = (sectionId: 'media' | 'network') => (
    <Tooltip label="Fills the section with the values a new coordinator starts with; nothing is saved until you save">
      <Button size="xs" variant="subtle" color="gray" leftSection={<PanelIcon name="undo" size={14} />}
        disabled={!defaults.data || isDefault(sectionId)} onClick={() => resetSection(sectionId)}>
        Reset to defaults
      </Button>
    </Tooltip>
  )

  return (
    <Stack gap="xl">
      <div className="page-heading">
        <div>
          <div className="eyebrow">COORDINATOR</div>
          <Title order={1}>Settings<span className="heading-dot">.</span></Title>
          <Text c="dimmed" mt={8}>
            Saved settings apply at once, without a restart, and reach connected users. Users with the permission
            change the same settings from the client; this page follows them.
          </Text>
        </div>
        <Group gap="xs">
          {saved.isDefault && <Badge variant="light">Default coordinator</Badge>}
          <NodeAddress host={saved.ip} port={saved.port} />
          {coordinator && <StateBadge state={coordinator.state} />}
        </Group>
      </div>

      {changedElsewhere && (
        <Alert color="yellow" title="The settings were changed elsewhere" className="settings-conflict">
          <Group justify="space-between" gap="sm">
            <span>
              Someone saved other settings while you were editing. Your edits cannot be saved over them: load the new
              values and make your change again.
            </span>
            <Button size="xs" variant="light" color="yellow" onClick={loadLatest}>Load the new values, drop my edits</Button>
          </Group>
        </Alert>
      )}

      <div className="settings-layout">
        <aside className="settings-aside">
          <TextInput aria-label="Search settings" placeholder="Find a setting…" leftSection={<PanelIcon name="search" size={16} />}
            value={search} onChange={event => setSearch(event.currentTarget.value)}
            rightSection={search && <ActionIcon size="sm" variant="subtle" color="gray" aria-label="Clear the search" onClick={() => setSearch('')}><PanelIcon name="close" size={14} /></ActionIcon>} />
          <nav className="settings-nav" aria-label="Settings sections">
            {sections.map(item => (
              <a key={item.id} href={`#settings-${item.id}`} className={active === item.id && !query ? 'is-active' : undefined}
                onClick={event => { event.preventDefault(); jump(item.id) }}>
                <PanelIcon name={item.icon} size={16} />
                <span>{item.label}</span>
                {errorSections.has(item.id)
                  ? <span className="settings-nav-mark is-error" title="Has values that are not valid" />
                  : changesBySection[item.id] && <span className="settings-nav-mark" title={`${changesBySection[item.id]} unsaved`} />}
              </a>
            ))}
          </nav>
        </aside>

        <SearchContext.Provider value={query}>
          <div className={`settings-content${query ? ' is-searching' : ''}`}>
            <div className="empty-state settings-no-results">
              <PanelIcon name="search" size={30} />
              <Text fw={600}>No setting matches “{search}”</Text>
              <Text size="sm" c="dimmed">Try another word, or clear the search.</Text>
            </div>

            <SettingsSection section={section('general')} changes={changesBySection.general}>
              <SettingRow label="Name" description="Shown to users in the client" changed={changed('name')} onRevert={revert('name')}>
                <TextInput aria-label="Name" required value={form.name} onChange={e => set('name')(e.currentTarget.value)}
                  error={fieldErrors.take('Name')} />
              </SettingRow>
              <SettingRow label="Listen address" description="0.0.0.0 listens on every interface. A new address or port restarts the coordinator"
                keywords="ip port" changed={changed('ip', 'port')} onRevert={revert('ip', 'port')}>
                <div className="settings-address">
                  <TextInput aria-label="Listen IP" required value={form.ip} onChange={e => set('ip')(e.currentTarget.value)}
                    error={fieldErrors.take('Ip')} />
                  <NumberInput aria-label="Port" required min={1} max={65535} allowDecimal={false} hideControls
                    value={form.port} onChange={set('port')} error={fieldErrors.take('Port')} />
                </div>
              </SettingRow>
              <SettingRow label="Public address" description="The domain or IP users reach the coordinator by. Login links point at it and Let's Encrypt issues the certificate for it; empty uses the server's PUBLIC_HOST"
                keywords="domain host dns public certificate" changed={changed('publicHost')} onRevert={revert('publicHost')}>
                <TextInput aria-label="Public address" placeholder="chat.example.com" value={form.publicHost}
                  onChange={e => set('publicHost')(e.currentTarget.value)} error={fieldErrors.take('PublicHost')} />
              </SettingRow>
              {movesEndpoint && (
                <Alert color="yellow" className="settings-row-alert" title="The coordinator will restart">
                  Saving disconnects every user, and they have to connect to the new address.
                </Alert>
              )}
              <SettingRow label="Message of the day" description="Shown to users when they connect" keywords="motd"
                changed={changed('motdEnabled')} onRevert={revert('motdEnabled')}>
                <Switch aria-label="Show the message of the day" checked={form.motdEnabled}
                  onChange={e => set('motdEnabled')(e.currentTarget.checked)} />
              </SettingRow>
              <SettingRow label="Message text" keywords="motd message of the day" stacked changed={changed('motdText')} onRevert={revert('motdText')}>
                <Textarea aria-label="Message of the day" autosize minRows={2} value={form.motdText}
                  placeholder={form.motdEnabled ? 'Welcome!' : 'Turn the message on to edit it'}
                  onChange={e => set('motdText')(e.currentTarget.value)} disabled={!form.motdEnabled}
                  error={fieldErrors.take('Motd.Text')} />
              </SettingRow>

              <SettingGroup label="Browser client" />
              <SettingRow label="Web client" keywords="browser web app wasm"
                description="Serves FlowRate in the browser at /app on the port of this coordinator: opening the address of the server in a browser opens the client on it. Off: /app is not there"
                changed={changed('webClientEnabled')} onRevert={revert('webClientEnabled')}>
                <Switch aria-label="Serve the web client" checked={form.webClientEnabled}
                  onChange={e => set('webClientEnabled')(e.currentTarget.checked)} />
              </SettingRow>
              <WebClientNotes coordinatorId={id} enabled={form.webClientEnabled} host={form.publicHost.trim()}
                port={toNumber(form.port)} />
            </SettingsSection>

            <SettingsSection section={section('users')} changes={changesBySection.users}>
              <SettingGroup label="Limits" />
              <SettingRow label="Max online users" description="Further logins are refused while this many are online"
                changed={changed('maxOnlineUsers')} onRevert={revert('maxOnlineUsers')}>
                <NumberInput aria-label="Max online users" required min={1} allowDecimal={false} thousandSeparator=" "
                  value={form.maxOnlineUsers} onChange={set('maxOnlineUsers')} error={fieldErrors.take('MaxOnlineUsers')} />
              </SettingRow>
              {onlineCount !== undefined && onlineCount > toNumber(form.maxOnlineUsers) && (
                <Alert color="yellow" className="settings-row-alert">
                  {onlineCount} users are online now. They stay connected; new logins wait until fewer are online.
                </Alert>
              )}
              <SettingRow label="Max registered users" description="New users are refused once this many are registered"
                changed={changed('maxUsers')} onRevert={revert('maxUsers')}>
                <NumberInput aria-label="Max registered users" required min={1} allowDecimal={false} thousandSeparator=" "
                  value={form.maxUsers} onChange={set('maxUsers')} error={fieldErrors.take('MaxUsers')} />
              </SettingRow>
              <SettingRow label="Max bots" description="Bots count apart from users; 0 lets none be made. Debug bots are not counted"
                hint={defaults.data && toNumber(form.maxBots) !== defaults.data.maxBots ? `Default: ${defaults.data.maxBots}` : undefined}
                changed={changed('maxBots')} onRevert={revert('maxBots')}>
                <NumberInput aria-label="Max bots" required min={0} allowDecimal={false} thousandSeparator=" "
                  value={form.maxBots} onChange={set('maxBots')} error={fieldErrors.take('MaxBots')} />
              </SettingRow>

              <SettingGroup label="Access" />
              <SettingRow label="Server password" description="Asked once from every new device. Users already online are not asked"
                changed={changed('passwordMode', 'newPassword')} onRevert={revert('passwordMode', 'newPassword')}>
                <Stack gap={6} align="flex-end">
                  <Badge size="sm" variant="light" color={saved.isPasswordProtected ? 'blue' : 'gray'}>
                    {saved.isPasswordProtected ? 'Password set' : 'No password'}
                  </Badge>
                  <SegmentedControl size="xs" value={form.passwordMode} onChange={value => set('passwordMode')(value as PasswordMode)}
                    data={[
                      { value: 'keep', label: 'Keep' },
                      { value: 'set', label: saved.isPasswordProtected ? 'Change' : 'Set' },
                      { value: 'remove', label: 'Remove', disabled: !saved.isPasswordProtected },
                    ]} />
                </Stack>
              </SettingRow>
              {form.passwordMode === 'set' && (
                <SettingRow label="New password" keywords="server password">
                  <PasswordInput aria-label="New password" required value={form.newPassword}
                    onChange={e => set('newPassword')(e.currentTarget.value)} error={fieldErrors.take('NewPassword')} />
                </SettingRow>
              )}
              <SettingRow label="Allowed IPs" description="When not empty, only these addresses may connect" stacked
                keywords="access list whitelist" changed={changed('allowedIps')} onRevert={revert('allowedIps')}>
                <TagsInput aria-label="Allowed IPs" placeholder="Type an IP and press Enter" value={form.allowedIps}
                  onChange={set('allowedIps')} error={fieldErrors.take('AccessList.AllowedIps')} />
              </SettingRow>
            </SettingsSection>

            <SettingsSection section={section('media')} changes={changesBySection.media} actions={resetButton('media')}>
              <SettingGroup label="Files" />
              <SettingRow label="Max file size" description="Larger files are refused" hint={sizeHint(form.maxFileSizeMb)}
                changed={changed('maxFileSizeMb')} onRevert={revert('maxFileSizeMb')}>
                <NumberInput aria-label="Max file size, MB" required min={1} allowDecimal={false} thousandSeparator=" "
                  rightSection={<Unit>MB</Unit>} rightSectionPointerEvents="none"
                  value={form.maxFileSizeMb} onChange={set('maxFileSizeMb')} error={fieldErrors.take('Media.MaxFileSizeBytes')} />
              </SettingRow>
              <SettingRow label="Storage quota" description="All files of the coordinator together; 0 leaves the storage unlimited"
                hint={toNumber(form.storageQuotaMb) === 0 ? 'Unlimited' : sizeHint(form.storageQuotaMb)}
                changed={changed('storageQuotaMb')} onRevert={revert('storageQuotaMb')}>
                <NumberInput aria-label="Storage quota, MB" required min={0} allowDecimal={false} thousandSeparator=" "
                  rightSection={<Unit>MB</Unit>} rightSectionPointerEvents="none"
                  value={form.storageQuotaMb} onChange={set('storageQuotaMb')} error={fieldErrors.take('Media.StorageQuotaBytes')} />
              </SettingRow>

              <SettingGroup label="Images" />
              <SettingRow label="Compressed image side" description="Clients reduce images to this longest side when they compress them"
                changed={changed('imageMaxSide')} onRevert={revert('imageMaxSide')}>
                <NumberInput aria-label="Compressed image side, px" required min={320} max={16384} allowDecimal={false}
                  rightSection={<Unit>px</Unit>} rightSectionPointerEvents="none"
                  value={form.imageMaxSide} onChange={set('imageMaxSide')} error={fieldErrors.take('Media.ImageMaxSide')} />
              </SettingRow>
              <SettingRow label="Compressed image quality" description="JPEG or WebP quality, from 30 to 100"
                changed={changed('imageQuality')} onRevert={revert('imageQuality')}>
                <NumberInput aria-label="Compressed image quality" required min={30} max={100} allowDecimal={false}
                  value={form.imageQuality} onChange={set('imageQuality')} error={fieldErrors.take('Media.ImageQuality')} />
              </SettingRow>
              <SettingRow label="Allow uncompressed images" description="Off: images larger than the compressed side are refused, so users can only send them compressed"
                changed={changed('allowOriginalImages')} onRevert={revert('allowOriginalImages')}>
                <Switch aria-label="Allow uncompressed images" checked={form.allowOriginalImages}
                  onChange={event => set('allowOriginalImages')(event.currentTarget.checked)} />
              </SettingRow>

              <SettingGroup label="Videos" />
              <SettingRow label="Compressed video side" description="Clients reduce videos to this shorter side when they compress them, like 720 for 720p"
                hint={`${toNumber(form.videoMaxSide)}p`} changed={changed('videoMaxSide')} onRevert={revert('videoMaxSide')}>
                <NumberInput aria-label="Compressed video side, px" required min={240} max={2160} allowDecimal={false}
                  rightSection={<Unit>px</Unit>} rightSectionPointerEvents="none"
                  value={form.videoMaxSide} onChange={set('videoMaxSide')} error={fieldErrors.take('Media.VideoMaxSide')} />
              </SettingRow>
              <SettingRow label="Allow uncompressed videos" description="Off: only MP4 videos within the compressed side and its bitrate are taken, so users can only send them compressed"
                changed={changed('allowOriginalVideos')} onRevert={revert('allowOriginalVideos')}>
                <Switch aria-label="Allow uncompressed videos" checked={form.allowOriginalVideos}
                  onChange={event => set('allowOriginalVideos')(event.currentTarget.checked)} />
              </SettingRow>

              <SettingGroup label="Uploads" />
              <SettingRow label="Unattached uploads per user" description="Files uploaded but not sent in a message yet"
                changed={changed('maxUnattachedUploads')} onRevert={revert('maxUnattachedUploads')}>
                <NumberInput aria-label="Unattached uploads per user" required min={1} max={1000} allowDecimal={false}
                  rightSection={<Unit>files</Unit>} rightSectionPointerEvents="none" rightSectionWidth={44}
                  value={form.maxUnattachedUploads} onChange={set('maxUnattachedUploads')} error={fieldErrors.take('Uploads.MaxUnattachedPerUser')} />
              </SettingRow>
              <SettingRow label="Unattached upload lifetime" description="Unsent files are deleted after this" hint={hoursHint(form.unattachedLifetimeHours)}
                changed={changed('unattachedLifetimeHours')} onRevert={revert('unattachedLifetimeHours')}>
                <NumberInput aria-label="Unattached upload lifetime, h" required min={1} max={720} allowDecimal={false}
                  rightSection={<Unit>h</Unit>} rightSectionPointerEvents="none"
                  value={form.unattachedLifetimeHours} onChange={set('unattachedLifetimeHours')} error={fieldErrors.take('Uploads.UnattachedLifetimeHours')} />
              </SettingRow>
              <SettingRow label="Media token lifetime" description="How long a token for uploads and downloads stays valid; issued tokens keep their old expiry"
                changed={changed('tokenLifetimeMinutes')} onRevert={revert('tokenLifetimeMinutes')}>
                <NumberInput aria-label="Media token lifetime, min" required min={1} max={1440} allowDecimal={false}
                  rightSection={<Unit>min</Unit>} rightSectionPointerEvents="none" rightSectionWidth={40}
                  value={form.tokenLifetimeMinutes} onChange={set('tokenLifetimeMinutes')} error={fieldErrors.take('Uploads.TokenLifetimeMinutes')} />
              </SettingRow>
            </SettingsSection>

            <SettingsSection section={section('network')} changes={changesBySection.network} actions={resetButton('network')}>
              <SettingGroup label="Heartbeat" />
              <SettingRow label="Check interval" description="How often clients report that they are alive" keywords="heartbeat"
                changed={changed('heartbeatInterval')} onRevert={revert('heartbeatInterval')}>
                <NumberInput aria-label="Check interval, s" required min={1} max={3600} allowDecimal={false}
                  rightSection={<Unit>s</Unit>} rightSectionPointerEvents="none"
                  value={form.heartbeatInterval} onChange={set('heartbeatInterval')} error={fieldErrors.take('Heartbeat.IntervalSeconds')} />
              </SettingRow>
              <SettingRow label="Timeout" description="A client silent for longer is disconnected" keywords="heartbeat"
                hint={toNumber(form.heartbeatInterval) > 0 ? `≈ ${Math.floor(toNumber(form.heartbeatTimeout) / toNumber(form.heartbeatInterval))} missed checks` : undefined}
                changed={changed('heartbeatTimeout')} onRevert={revert('heartbeatTimeout')}>
                <NumberInput aria-label="Timeout, s" required min={1} max={3600} allowDecimal={false}
                  rightSection={<Unit>s</Unit>} rightSectionPointerEvents="none"
                  value={form.heartbeatTimeout} onChange={set('heartbeatTimeout')} error={fieldErrors.take('Heartbeat.TimeoutSeconds')} />
              </SettingRow>

              <SettingGroup label="Rate limits" />
              <SettingRow label="Requests per period" stacked keywords={`rate limits ${rateGroups.map(group => group.label).join(' ')}`}
                description="At most this many requests of a group per period, for each connection. A request over the limit is refused; new limits start every connection with a full budget"
                changed={changed('rates')} onRevert={revert('rates')}>
                <Table.ScrollContainer minWidth={560}>
                  <Table verticalSpacing={4} className="settings-rates">
                    <Table.Thead>
                      <Table.Tr>
                        <Table.Th>Requests</Table.Th>
                        <Table.Th w={120}>Count</Table.Th>
                        <Table.Th w={130}>Period</Table.Th>
                        <Table.Th w={100} ta="right">Rate</Table.Th>
                      </Table.Tr>
                    </Table.Thead>
                    <Table.Tbody>
                      {rateGroups.map(({ key, label, description }) => {
                        const field = `RateLimits.${key}`
                        return (
                          <Table.Tr key={key} className={changedRates.includes(key) ? 'is-changed' : undefined}>
                            <Table.Td>
                              <Text size="sm">{label}</Text>
                              <Text size="xs" c="dimmed">{description}</Text>
                            </Table.Td>
                            <Table.Td>
                              <NumberInput aria-label={`${label}: count`} size="xs" required min={1} allowDecimal={false} hideControls
                                thousandSeparator=" " value={form.rates[key].count} onChange={setRate(key, 'count')}
                                error={fieldErrors.take(`${field}.Count`)} />
                            </Table.Td>
                            <Table.Td>
                              <NumberInput aria-label={`${label}: period, s`} size="xs" required min={0.001} decimalScale={3} hideControls
                                rightSection={<Unit>s</Unit>} rightSectionPointerEvents="none"
                                value={form.rates[key].periodSeconds} onChange={setRate(key, 'periodSeconds')}
                                error={fieldErrors.take(`${field}.PeriodSeconds`)} />
                            </Table.Td>
                            <Table.Td ta="right"><span className="mono-text">{rateHint(form.rates[key])}</span></Table.Td>
                          </Table.Tr>
                        )
                      })}
                    </Table.Tbody>
                  </Table>
                </Table.ScrollContainer>
              </SettingRow>
              <SettingRow label="Refusals before closing" description="A connection refused this often within the window is closed" keywords="rate limits"
                changed={changed('maxRejectionsPerWindow')} onRevert={revert('maxRejectionsPerWindow')}>
                <NumberInput aria-label="Refusals before closing" required min={1} allowDecimal={false}
                  value={form.maxRejectionsPerWindow} onChange={set('maxRejectionsPerWindow')} error={fieldErrors.take('RateLimits.MaxRejectionsPerWindow')} />
              </SettingRow>
              <SettingRow label="Refusal window" keywords="rate limits" changed={changed('rejectionWindowSeconds')} onRevert={revert('rejectionWindowSeconds')}>
                <NumberInput aria-label="Refusal window, s" required min={1} max={86400} allowDecimal={false}
                  rightSection={<Unit>s</Unit>} rightSectionPointerEvents="none"
                  value={form.rejectionWindowSeconds} onChange={set('rejectionWindowSeconds')} error={fieldErrors.take('RateLimits.RejectionWindowSeconds')} />
              </SettingRow>
              <SettingRow label="Connections per IP" description="Raise it when clients come through a proxy or a shared address"
                changed={changed('maxConnectionsPerIp')} onRevert={revert('maxConnectionsPerIp')}>
                <NumberInput aria-label="Connections per IP" required min={1} allowDecimal={false}
                  value={form.maxConnectionsPerIp} onChange={set('maxConnectionsPerIp')} error={fieldErrors.take('RateLimits.MaxConnectionsPerIp')} />
              </SettingRow>
            </SettingsSection>

            <SettingsSection section={section('proxy')} changes={changesBySection.proxy}>
              <ProxySettings id={id} form={form} set={set} changed={changed} revert={revert}
                hasPassword={saved.proxy?.hasPassword ?? false} pushTransport={saved.pushTransport ?? 'None'} errors={proxyErrors} />
            </SettingsSection>

            <SettingsSection section={section('sfu')} changes={changesBySection.sfu}>
              <SettingRow label="Nodes" stacked keywords="sfu voice media"
                description="Sessions on a removed or disabled node move to another one"
                changed={changed('sfuNodeIds')} onRevert={revert('sfuNodeIds')}>
                <QueryState query={sfuNodes}>
                  {nodes => <SfuNodesPicker nodes={nodes} value={form.sfuNodeIds} onChange={set('sfuNodeIds')} error={sfuNodesError} />}
                </QueryState>
              </SettingRow>
            </SettingsSection>

            <SaveStatus error={update.error} otherErrors={fieldErrors.rest()} />

            {/* Applies by itself, apart from the form */}
            {!query && <CertificateSection owner={id} />}

            {(isDirty || justSaved || update.isPending) && (
              <div className={`settings-savebar${justSaved && !isDirty ? ' is-saved' : ''}`} role="status">
                {justSaved && !isDirty
                  ? <Text size="sm" c="green" fw={500} mr="auto">Saved and applied</Text>
                  : <Text size="sm" mr="auto"><b>{changeCount}</b> unsaved {changeCount === 1 ? 'change' : 'changes'}</Text>}
                {isDirty && (
                  <>
                    <Button variant="default" disabled={update.isPending} onClick={() => setForm(initial)}>Discard</Button>
                    <Button disabled={changedElsewhere} loading={update.isPending}
                      color={movesEndpoint ? 'yellow' : undefined}
                      onClick={movesEndpoint ? () => setConfirmingRestart(true) : save}>
                      {movesEndpoint ? 'Save and restart' : 'Save'}
                    </Button>
                  </>
                )}
              </div>
            )}
          </div>
        </SearchContext.Provider>
      </div>

      <RestartConfirmation opened={confirmingRestart} onClose={() => setConfirmingRestart(false)}
        onConfirm={() => {
          setConfirmingRestart(false)
          save()
        }} />

      <Modal opened={blocker.state === 'blocked'} onClose={() => blocker.reset?.()} title="Leave without saving?" centered>
        <Stack>
          <Text size="sm">You have {changeCount} unsaved {changeCount === 1 ? 'change' : 'changes'}. They are lost if you leave this page.</Text>
          <Group justify="flex-end">
            <Button variant="default" onClick={() => blocker.reset?.()}>Stay</Button>
            <Button color="red" onClick={() => blocker.proceed?.()}>Leave and drop them</Button>
          </Group>
        </Stack>
      </Modal>
    </Stack>
  )
}

function SettingsSection({ section, changes, actions, children }: {
  section: (typeof sections)[number]
  changes?: number
  actions?: ReactNode
  children: ReactNode
}) {
  return (
    <section id={`settings-${section.id}`} className="data-section settings-card" aria-label={section.label}>
      <div className="section-heading">
        <div>
          <Group gap="sm">
            <span className="section-icon"><PanelIcon name={section.icon} /></span>
            <Title order={3}>{section.label}</Title>
            {changes ? <Badge size="xs" variant="light">{changes} unsaved</Badge> : null}
          </Group>
          <Text size="sm" c="dimmed" mt={6}>{section.description}</Text>
        </div>
        {actions}
      </div>
      <div className="settings-rows">{children}</div>
    </section>
  )
}

/** A small heading over the rows of one topic inside a section; hidden while searching. */
const SettingGroup = ({ label }: { label: string }) => <div className="settings-group-label">{label}</div>

/**
 * One setting: what it is on the left, its control on the right, or below when `stacked`. A changed value is marked
 * and can be put back to the saved one. Rows the search does not match are left out.
 */
function SettingRow({ label, description, keywords, hint, stacked, changed, onRevert, children }: {
  label: string
  description?: string
  keywords?: string
  hint?: string
  stacked?: boolean
  changed?: boolean
  onRevert?: () => void
  children: ReactNode
}) {
  if (!useMatches(label, description, keywords))
    return null

  return (
    <div className={`setting-row${stacked ? ' is-stacked' : ''}${changed ? ' is-changed' : ''}`}>
      <div className="setting-text">
        <div className="setting-label">
          <span>{label}</span>
          {changed && onRevert && (
            <Tooltip label="Back to the saved value">
              <ActionIcon size="xs" variant="subtle" color="gray" aria-label={`Put ${label} back`} onClick={onRevert}>
                <PanelIcon name="undo" size={12} />
              </ActionIcon>
            </Tooltip>
          )}
        </div>
        {description && <div className="setting-description">{description}</div>}
      </div>
      <div className="setting-control">
        {children}
        {hint && <div className="setting-hint">{hint}</div>}
      </div>
    </div>
  )
}

interface ProxyErrors {
  host?: string
  port?: string
  username?: string
  newPassword?: string
  routes: Partial<Record<ProxyService, string>>
}

interface CheckState {
  pending: boolean
  result?: ProxyCheck
  error?: string
}

/**
 * The SOCKS5 proxy, the route of every service through it, and a try of each service under the values of the form,
 * which need not be saved. Whatever is behind the proxy is set up on the server, not here.
 */
function ProxySettings({ id, form, set, changed, revert, hasPassword, pushTransport, errors }: {
  id: string
  form: Form
  set: <K extends keyof Form>(key: K) => (value: Form[K]) => void
  changed: (...keys: (keyof Form)[]) => boolean
  revert: (...keys: (keyof Form)[]) => () => void
  hasPassword: boolean
  pushTransport: PushTransport
  errors: ProxyErrors
}) {
  const [checks, setChecks] = useState<Partial<Record<ProxyService, CheckState>>>({})
  const [checkUrl, setCheckUrl] = useState('')
  const hasHost = form.proxyHost.trim() !== ''
  const routeKeys = proxyServices.map(item => item.field)

  const check = async (service: ProxyService, route: ProxyRoute) => {
    setChecks(current => ({ ...current, [service]: { pending: true } }))
    try {
      const result = await checkProxy(id, {
        ...toProxy(form),
        service,
        route,
        url: service === 'LinkPreviews' ? toOptionalText(checkUrl) : null,
      })
      setChecks(current => ({ ...current, [service]: { pending: false, result } }))
    } catch (error) {
      const message = error instanceof ApiError && Object.keys(error.errors).length > 0
        ? Object.values(error.errors).flat().join(' ')
        : error instanceof Error ? error.message : String(error)
      setChecks(current => ({ ...current, [service]: { pending: false, error: message } }))
    }
  }

  const passwordError = errors.newPassword

  return (
    <>
      <SettingRow label="Make link previews" description="Off: no page is fetched for a link; previews already made stay"
        changed={changed('linkPreviewsEnabled')} onRevert={revert('linkPreviewsEnabled')}>
        <Switch aria-label="Make link previews" checked={form.linkPreviewsEnabled}
          onChange={event => set('linkPreviewsEnabled')(event.currentTarget.checked)} />
      </SettingRow>

      <SettingGroup label="SOCKS5 proxy" />
      <SettingRow label="Proxy address" keywords="socks5 host port"
        description="A host name or an IP address; empty for no proxy. What is behind it, such as a VLESS or Hysteria2 outbound of sing-box or Xray, is set up on the server"
        changed={changed('proxyHost', 'proxyPort')} onRevert={revert('proxyHost', 'proxyPort')}>
        <div className="settings-address">
          <TextInput aria-label="Proxy host" placeholder="127.0.0.1" value={form.proxyHost}
            onChange={e => set('proxyHost')(e.currentTarget.value)} error={errors.host} />
          <NumberInput aria-label="Proxy port" min={1} max={65535} allowDecimal={false} hideControls disabled={!hasHost}
            value={form.proxyPort} onChange={set('proxyPort')} error={errors.port} />
        </div>
      </SettingRow>
      <SettingRow label="Username" description="Empty when the proxy wants no credentials" keywords="proxy socks5"
        changed={changed('proxyUsername')} onRevert={revert('proxyUsername')}>
        <TextInput aria-label="Proxy username" disabled={!hasHost} value={form.proxyUsername}
          onChange={e => set('proxyUsername')(e.currentTarget.value)} error={errors.username} />
      </SettingRow>
      <SettingRow label="Password" keywords="proxy socks5" changed={changed('proxyPasswordMode', 'proxyNewPassword')}
        onRevert={revert('proxyPasswordMode', 'proxyNewPassword')}>
        <Stack gap={6} align="flex-end">
          <Badge size="sm" variant="light" color={hasPassword ? 'blue' : 'gray'}>{hasPassword ? 'Password set' : 'No password'}</Badge>
          <SegmentedControl size="xs" value={form.proxyPasswordMode} disabled={!hasHost}
            onChange={value => set('proxyPasswordMode')(value as PasswordMode)}
            data={[
              { value: 'keep', label: 'Keep' },
              { value: 'set', label: hasPassword ? 'Change' : 'Set' },
              { value: 'remove', label: 'Remove', disabled: !hasPassword },
            ]} />
          {form.proxyPasswordMode !== 'set' && passwordError !== undefined && (
            <Text size="xs" c="red">A username needs a password: set one.</Text>
          )}
        </Stack>
      </SettingRow>
      {form.proxyPasswordMode === 'set' && (
        <SettingRow label="New proxy password" keywords="proxy socks5">
          <PasswordInput aria-label="New proxy password" required value={form.proxyNewPassword}
            onChange={e => set('proxyNewPassword')(e.currentTarget.value)} error={passwordError} />
        </SettingRow>
      )}
      <SettingRow label="The proxy looks up host names" keywords="remote dns"
        description="For link previews only. Helps where the local DNS answers falsely, but the address is then not checked to be public: the proxy itself must not reach private networks"
        changed={changed('proxyRemoteDns')} onRevert={revert('proxyRemoteDns')}>
        <Switch aria-label="The proxy looks up host names" disabled={!hasHost} checked={form.proxyRemoteDns}
          onChange={event => set('proxyRemoteDns')(event.currentTarget.checked)} />
      </SettingRow>

      <SettingGroup label="Services" />
      <SettingRow label="Routes through the proxy" stacked keywords={`proxy ${proxyServices.map(item => item.label).join(' ')} try check`}
        description="Straight, through the proxy only when the service is unreachable straight, or always. Try uses the values of the form, saved or not"
        changed={changed(...routeKeys)} onRevert={revert(...routeKeys)}>
        <Stack gap="sm">
          {proxyServices.map(({ service, field, label, description, transport }) => {
            const unused = transport !== null && transport !== pushTransport
            const state = checks[service]
            const routeError = errors.routes[service]
            return (
              <div key={service} className={`proxy-service${changed(field) ? ' is-changed' : ''}`}>
                <div className="proxy-service-text">
                  <Text size="sm" fw={500} c={unused ? 'dimmed' : undefined}>{label}</Text>
                  <Text size="xs" c="dimmed">
                    {unused
                      ? pushTransport === 'None' ? 'This server sends no push notifications' : 'This server sends pushes the other way; the choice is kept for when that changes'
                      : description}
                  </Text>
                  {state?.result && <CheckResult result={state.result} />}
                  {state?.error && <Text size="xs" c="red">{state.error}</Text>}
                  {routeError && <Text size="xs" c="red">Set up the proxy first, or keep this service straight.</Text>}
                </div>
                <Group gap="xs" wrap="nowrap" className="proxy-service-controls">
                  <SegmentedControl size="xs" data={proxyRoutes} value={form[field]}
                    onChange={value => set(field)(value as ProxyRoute)} disabled={!hasHost && form[field] === 'Off'} />
                  <Button size="xs" variant="light" loading={state?.pending} disabled={unused}
                    onClick={() => void check(service, form[field])}>
                    Try
                  </Button>
                </Group>
              </div>
            )
          })}
        </Stack>
      </SettingRow>
      <SettingRow label="Page to try link previews with" description="Empty tries a standard page" keywords="proxy check url">
        <TextInput aria-label="Page to try link previews with" placeholder="https://example.com" value={checkUrl}
          onChange={e => setCheckUrl(e.currentTarget.value)} />
      </SettingRow>
    </>
  )
}

function CheckResult({ result }: { result: ProxyCheck }) {
  const route = result.route === 'Proxy' ? 'via proxy' : result.route === 'Direct' ? 'straight' : null
  const detail = result.success ? result.detail : result.error ?? 'unknown error'
  return (
    <Group gap={6} mt={4} wrap="nowrap" align="flex-start">
      <Badge size="sm" variant="light" color={result.success ? 'green' : 'red'}>
        {result.success ? 'Works' : 'Failed'}{route && ` · ${route}`} · {Math.round(result.elapsedMs)} ms
      </Badge>
      {detail && <Text size="xs" c={result.success ? 'dimmed' : 'red'} style={{ overflowWrap: 'anywhere' }}>{detail}</Text>}
    </Group>
  )
}

function RestartConfirmation({ opened, onClose, onConfirm }: {
  opened: boolean
  onClose: () => void
  onConfirm: () => void
}) {
  return (
    <Modal opened={opened} onClose={onClose} title="Restart the coordinator?" centered>
      <Stack>
        <Text size="sm">
          The coordinator restarts on the new address or port. Every user is disconnected and has to connect to the
          new address.
        </Text>
        <Group justify="flex-end">
          <Button variant="default" onClick={onClose}>Cancel</Button>
          <Button color="yellow" onClick={onConfirm}>Save and restart</Button>
        </Group>
      </Stack>
    </Modal>
  )
}

function SfuNodesPicker({ nodes, value, onChange, error }: {
  nodes: SfuNode[]
  value: string[]
  onChange: (value: string[]) => void
  error?: ReactNode
}) {
  if (nodes.length === 0)
    return <Text size="sm" c="dimmed">The orchestrator has no SFU nodes. Add one on the SFU nodes page.</Text>

  return (
    <Checkbox.Group value={value} onChange={onChange} error={error}>
      <SimpleGrid cols={{ base: 1, sm: 2 }} spacing="sm">
        {nodes.map(node => (
          <Checkbox.Card key={node.id} value={String(node.id)} className="sfu-card" radius="md">
            <Group wrap="nowrap" align="flex-start" gap="sm">
              <Checkbox.Indicator mt={2} />
              <div className="sfu-card-text">
                <Text size="sm" fw={600}>{node.name}</Text>
                <span className="mono-text">{node.host}:{node.port}</span>
                <div><SfuNodeStatusBadge node={node} /></div>
              </div>
            </Group>
          </Checkbox.Card>
        ))}
      </SimpleGrid>
    </Checkbox.Group>
  )
}

function SaveStatus({ error, otherErrors }: { error: Error | null, otherErrors: string[] }) {
  // A conflict is told by the notice of newer settings above
  if (!error || isConflict(error))
    return null

  // Field errors are shown next to their fields
  if (error instanceof ApiError && error.status === 400 && otherErrors.length === 0)
    return <Alert color="red">Some values are not valid; the sections marked red in the list have them.</Alert>

  return (
    <Alert color="red" title="Could not save">
      {otherErrors.length > 0 ? otherErrors.map(message => <div key={message}>{message}</div>) : error.message}
    </Alert>
  )
}

/** Hands validation errors of the server to the fields; the ones no field took are shown together. */
class FieldErrors {
  private readonly errors: Map<string, string[]>

  constructor(errors: Record<string, string[]>) {
    // The server names fields as in C# ("Heartbeat.TimeoutSeconds"); compare without case
    this.errors = new Map(Object.entries(errors).map(([key, messages]) => [key.toLowerCase(), messages]))
  }

  take(field: string): string | undefined {
    const key = field.toLowerCase()
    const messages = this.errors.get(key)
    this.errors.delete(key)
    return messages?.join(' ')
  }

  rest(): string[] {
    return [...this.errors.values()].flat()
  }
}

/**
 * What the web client of a coordinator needs: a server built with it, and a certificate browsers trust, as a page and
 * its WebSocket cannot be let through a self-signed one the way the apps trust it by its fingerprint.
 */
function WebClientNotes({ coordinatorId, enabled, host, port }: {
  coordinatorId: string
  enabled: boolean
  host: string
  port: number
}) {
  const webClient = useWebClient()
  const certificate = useCertificate(coordinatorId)
  if (!webClient.data)
    return null

  if (!webClient.data.isInstalled)
    return (
      <Alert color="gray" className="settings-row-alert" title="Not in this build">
        This server was built without the web client, so turning it on serves nothing. The images of the releases
        have it; a build of your own takes it from web-client.json.
      </Alert>
    )

  if (!enabled)
    return null

  const address = `https://${host || window.location.hostname}:${port}/app/`
  return (
    <>
      {certificate.data?.certificate.isSelfSigned && (
        <Alert color="yellow" className="settings-row-alert" title="Browsers do not trust this certificate">
          The coordinator presents a self-signed certificate. A browser warns before it opens the page and refuses
          the connection to the server, unless the user accepts the certificate first. Give the coordinator a
          certificate of Let's Encrypt or your own in its certificate section.
        </Alert>
      )}
      <Text size="sm" c="dimmed" className="settings-row-alert">
        Web client {webClient.data.version ?? ''} at <a className="inline-link" href={address} target="_blank" rel="noreferrer">{address}</a>
        {' '}once saved.
      </Text>
    </>
  )
}

