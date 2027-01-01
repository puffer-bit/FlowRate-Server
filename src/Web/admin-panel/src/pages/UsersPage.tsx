import {
  ActionIcon,
  Alert,
  Badge,
  Button,
  Checkbox,
  Drawer,
  Group,
  Menu,
  Pagination,
  SegmentedControl,
  Select,
  SimpleGrid,
  Stack,
  Table,
  Text,
  TextInput,
  Title,
  Tooltip,
} from '@mantine/core'
import { useMemo, useState, type CSSProperties } from 'react'
import { Link, useNavigate, useParams } from 'react-router'
import { isNotFound, type CoordinatorUser, type Role } from '../api/client'
import { useCoordinatorUsers, useNow, useRoles, useSetUserRole } from '../api/hooks'
import { formatAgo, formatDateTime } from '../format'
import { TableLabel } from '../components/InfrastructureCells'
import { DeleteUserModal } from '../components/DeleteUserModal'
import { PanelIcon } from '../components/PanelIcon'
import { QueryState } from '../components/QueryState'
import { StatCard } from '../components/StatCard'
import { UserSecurityModal } from '../components/UserSecurityModal'

type Filter = 'all' | 'online' | 'bots' | 'banned'
type Sort = 'name' | 'lastSeen' | 'firstSeen' | 'id'

const pageSizes = ['25', '50', '100']

const toHex = (color: number | null | undefined) =>
  color == null ? undefined : `#${color.toString(16).padStart(6, '0')}`

const isOnline = (user: CoordinatorUser) => user.status !== 'Offline'
const isBot = (user: CoordinatorUser) => user.kind !== 'User'

const statusInfo: Record<CoordinatorUser['status'], { label: string, tone: string }> = {
  Online: { label: 'Online', tone: 'online' },
  Idle: { label: 'Idle', tone: 'warning' },
  Away: { label: 'Away', tone: 'warning' },
  DoNotDisturb: { label: 'Do not disturb', tone: 'danger' },
  Sleeping: { label: 'Sleeping', tone: 'muted' },
  Invisible: { label: 'Invisible', tone: 'muted' },
  Offline: { label: 'Offline', tone: 'off' },
}

export function UsersPage() {
  const { id = '' } = useParams()
  const roles = useRoles(id)
  const users = useCoordinatorUsers(id)

  if (isNotFound(roles.error) || isNotFound(users.error))
    return <Alert color="yellow" title="Coordinator not found">The link is wrong.</Alert>

  return (
    <Stack gap="xl">
      <div className="page-heading">
        <div>
          <div className="eyebrow">COORDINATOR</div>
          <Title order={1}>Users<span className="heading-dot">.</span></Title>
          <Text c="dimmed" mt={8}>
            Everyone who has connected: their status, roles and login. Roles themselves are made
            on the <Link className="inline-link" to={`/coordinators/${encodeURIComponent(id)}/roles`}>Roles</Link> page.
          </Text>
        </div>
        <Button variant="default" leftSection={<PanelIcon name="refresh" size={16} />}
          loading={users.isFetching || roles.isFetching}
          onClick={() => { void users.refetch(); void roles.refetch() }}>
          Refresh
        </Button>
      </div>

      <QueryState query={roles}>
        {roleData => (
          <QueryState query={users}>
            {userData => <UsersView coordinatorId={id} roles={roleData} users={userData} />}
          </QueryState>
        )}
      </QueryState>
    </Stack>
  )
}

function UsersView({ coordinatorId, roles, users }: { coordinatorId: string, roles: Role[], users: CoordinatorUser[] }) {
  const now = useNow()
  const [search, setSearch] = useState('')
  const [filter, setFilter] = useState<Filter>('all')
  const [roleFilter, setRoleFilter] = useState<string | null>(null)
  const [sort, setSort] = useState<Sort>('name')
  const [pageSize, setPageSize] = useState('25')
  const [page, setPage] = useState(1)
  const [openedId, setOpenedId] = useState<number | null>(null)
  const [securityOf, setSecurityOf] = useState<CoordinatorUser | null>(null)
  const [deleting, setDeleting] = useState<CoordinatorUser | null>(null)

  // Highest first, as they rank; @everyone is not given to anyone
  const ranked = useMemo(() => [...roles].reverse().filter(role => !role.isEveryone), [roles])
  const roleById = useMemo(() => new Map(roles.map(role => [role.id, role])), [roles])
  const userById = useMemo(() => new Map(users.map(user => [user.id, user])), [users])

  const rolesOf = (user: CoordinatorUser) => ranked.filter(role => user.roleIds.includes(role.id))
  const colorOf = (user: CoordinatorUser) => toHex(rolesOf(user).find(role => role.color != null)?.color)

  const visible = useMemo(() => {
    const query = search.trim().toLowerCase()
    const matches = users.filter(user => {
      if (filter === 'online' && !isOnline(user)) return false
      if (filter === 'bots' && !isBot(user)) return false
      if (filter === 'banned' && user.state !== 'Banned') return false
      if (roleFilter && !user.roleIds.includes(Number(roleFilter))) return false
      if (!query) return true
      return String(user.id) === query.replace(/^#/, '')
        || user.username.toLowerCase().includes(query)
        || (user.displayName?.toLowerCase().includes(query) ?? false)
        || (user.ip?.toLowerCase().includes(query) ?? false)
    })
    const byName = (a: CoordinatorUser, b: CoordinatorUser) => a.username.localeCompare(b.username, undefined, { sensitivity: 'base' })
    const compare: Record<Sort, (a: CoordinatorUser, b: CoordinatorUser) => number> = {
      name: byName,
      id: (a, b) => a.id - b.id,
      lastSeen: (a, b) => Number(isOnline(b)) - Number(isOnline(a)) || Date.parse(b.lastConnectionAtUtc) - Date.parse(a.lastConnectionAtUtc),
      firstSeen: (a, b) => Date.parse(b.firstConnectionAtUtc) - Date.parse(a.firstConnectionAtUtc),
    }
    return matches.sort(compare[sort])
  }, [users, search, filter, roleFilter, sort])

  const size = Number(pageSize)
  const pages = Math.max(1, Math.ceil(visible.length / size))
  const current = Math.min(page, pages)
  const shown = visible.slice((current - 1) * size, current * size)

  // Any change of what is listed starts from the first page
  const resetting = <T,>(set: (value: T) => void) => (value: T) => { set(value); setPage(1) }

  const opened = openedId == null ? null : userById.get(openedId) ?? null
  const counts = {
    online: users.filter(isOnline).length,
    bots: users.filter(isBot).length,
    banned: users.filter(user => user.state === 'Banned').length,
  }

  return (
    <>
      <SimpleGrid cols={{ base: 2, sm: 4 }}>
        <StatCard label="Users" value={users.length - counts.bots} icon="users" hint="People who have connected" />
        <StatCard label="Online now" value={counts.online} icon="activity" hint="Connected at the moment" />
        <StatCard label="Bots" value={counts.bots} icon="cpu" hint="Bot accounts, debug ones too" />
        <StatCard label="Banned" value={counts.banned} icon="shield" hint="Accounts with a global ban" />
      </SimpleGrid>

      <section className="data-section" aria-label="Users list">
        <div className="section-heading">
          <Group gap="sm">
            <span className="section-icon"><PanelIcon name="users" /></span>
            <Title order={3}>All users</Title>
            <Badge variant="light" color="gray">{visible.length}</Badge>
          </Group>
          <TextInput aria-label="Search users" placeholder="Name, #id or IP…" leftSection={<PanelIcon name="search" size={16} />}
            value={search} onChange={event => resetting(setSearch)(event.currentTarget.value)} />
        </div>

        <div className="users-toolbar">
          <SegmentedControl size="xs" value={filter} onChange={value => resetting(setFilter)(value as Filter)} data={[
            { value: 'all', label: `All ${users.length}` },
            { value: 'online', label: `Online ${counts.online}` },
            { value: 'bots', label: `Bots ${counts.bots}` },
            { value: 'banned', label: `Banned ${counts.banned}` },
          ]} />
          <Group gap="xs">
            <Select size="xs" w={170} aria-label="Filter by role" placeholder="Any role" clearable
              data={ranked.map(role => ({ value: String(role.id), label: role.name }))}
              value={roleFilter} onChange={resetting(setRoleFilter)} />
            <Select size="xs" w={170} aria-label="Sort by" allowDeselect={false} value={sort}
              onChange={value => resetting(setSort)((value ?? 'name') as Sort)} data={[
                { value: 'name', label: 'Sort: name' },
                { value: 'lastSeen', label: 'Sort: last seen' },
                { value: 'firstSeen', label: 'Sort: newest' },
                { value: 'id', label: 'Sort: ID' },
              ]} />
          </Group>
        </div>

        {users.length === 0
          ? <div className="empty-state"><PanelIcon name="users" size={30} /><Text fw={600}>No users yet</Text><Text size="sm" c="dimmed">Users appear here after they connect for the first time.</Text></div>
          : visible.length === 0
            ? <div className="empty-state"><PanelIcon name="search" size={30} /><Text fw={600}>Nobody matches</Text><Text size="sm" c="dimmed">Change the search or the filters.</Text></div>
            : (
              <Table.ScrollContainer minWidth={720}>
                <Table highlightOnHover className="infrastructure-table users-table">
                  <Table.Thead>
                    <Table.Tr>
                      <Table.Th><TableLabel icon="users">User</TableLabel></Table.Th>
                      <Table.Th><TableLabel icon="activity">Status</TableLabel></Table.Th>
                      <Table.Th><TableLabel icon="shield">Roles</TableLabel></Table.Th>
                      <Table.Th><TableLabel icon="network">IP</TableLabel></Table.Th>
                      <Table.Th><TableLabel icon="clock">Last seen</TableLabel></Table.Th>
                      <Table.Th aria-label="Actions" w={40} />
                    </Table.Tr>
                  </Table.Thead>
                  <Table.Tbody>
                    {shown.map(user => (
                      <Table.Tr key={user.id} className="users-row" onClick={() => setOpenedId(user.id)}>
                        <Table.Td><UserIdentity user={user} color={colorOf(user)} /></Table.Td>
                        <Table.Td><UserStatus user={user} /></Table.Td>
                        <Table.Td><RoleBadges roles={rolesOf(user)} /></Table.Td>
                        <Table.Td>{user.ip ? <span className="mono-text">{user.ip}</span> : <Text size="xs" c="dimmed">—</Text>}</Table.Td>
                        <Table.Td><LastSeen user={user} now={now} /></Table.Td>
                        <Table.Td onClick={event => event.stopPropagation()}>
                          <UserMenu coordinatorId={coordinatorId} user={user}
                            onOpen={() => setOpenedId(user.id)} onSecurity={() => setSecurityOf(user)}
                            onDelete={() => setDeleting(user)} />
                        </Table.Td>
                      </Table.Tr>
                    ))}
                  </Table.Tbody>
                </Table>
              </Table.ScrollContainer>
            )}

        {visible.length > 0 && (
          <div className="users-footer">
            <Text size="xs" c="dimmed">
              {(current - 1) * size + 1}–{Math.min(current * size, visible.length)} of {visible.length}
            </Text>
            <Group gap="sm">
              <Select size="xs" w={110} aria-label="Users per page" allowDeselect={false}
                data={pageSizes.map(value => ({ value, label: `${value} / page` }))}
                value={pageSize} onChange={value => resetting(setPageSize)(value ?? '25')} />
              {pages > 1 && <Pagination size="sm" total={pages} value={current} onChange={setPage} />}
            </Group>
          </div>
        )}
      </section>

      <Drawer opened={opened != null} onClose={() => setOpenedId(null)} position="right" size="md"
        title={opened ? (opened.displayName ?? opened.username) : ''}>
        {opened && (
          <UserDetails coordinatorId={coordinatorId} user={opened} ranked={ranked} roleById={roleById}
            owner={opened.ownerUserId == null ? null : userById.get(opened.ownerUserId) ?? null}
            color={colorOf(opened)} now={now} onSecurity={() => setSecurityOf(opened)}
            onDelete={() => setDeleting(opened)} />
        )}
      </Drawer>

      {securityOf && (
        <UserSecurityModal coordinatorId={coordinatorId} user={securityOf} onClose={() => setSecurityOf(null)} />
      )}

      {deleting && (
        <DeleteUserModal coordinatorId={coordinatorId} user={deleting} onClose={() => setDeleting(null)}
          onDeleted={() => { setDeleting(null); setOpenedId(null) }} />
      )}
    </>
  )
}

function UserAvatar({ user, color, size = 32 }: { user: CoordinatorUser, color?: string, size?: number }) {
  const letter = (user.displayName ?? user.username).trim().charAt(0).toUpperCase() || '?'
  const tone = statusInfo[user.status].tone
  return (
    <span className="user-avatar" style={{ width: size, height: size, fontSize: size * 0.42, '--avatar-color': color ?? 'var(--panel-accent)' } as CSSProperties}>
      {isBot(user) ? <PanelIcon name="cpu" size={size * 0.5} /> : letter}
      <span className={`user-presence user-presence--${tone}`} />
    </span>
  )
}

function UserIdentity({ user, color }: { user: CoordinatorUser, color?: string }) {
  return (
    <div className="user-identity">
      <UserAvatar user={user} color={color} />
      <div className="user-names">
        <Group gap={6} wrap="nowrap">
          <span className="user-display-name" style={color ? { color } : undefined}>
            {user.prefix && <span className="user-prefix">{user.prefix}</span>}
            {user.displayName ?? user.username}
          </span>
          <KindBadges user={user} />
        </Group>
        <span className="user-handle">@{user.username} · #{user.id}</span>
      </div>
    </div>
  )
}

function KindBadges({ user }: { user: CoordinatorUser }) {
  return (
    <>
      {user.kind === 'Bot' && <Badge size="xs" variant="light" color="blue">Bot</Badge>}
      {user.kind === 'DebugBot' && <Badge size="xs" variant="light" color="orange">Debug bot</Badge>}
      {user.state === 'Banned' && <Badge size="xs" variant="light" color="red">Banned</Badge>}
      {user.state === 'Suspended' && <Badge size="xs" variant="light" color="yellow">Suspended</Badge>}
      {user.state === 'System' && <Badge size="xs" variant="light" color="gray">System</Badge>}
    </>
  )
}

function UserStatus({ user }: { user: CoordinatorUser }) {
  const info = statusInfo[user.status]
  return (
    <span className="user-status">
      <span className={`user-status-dot user-presence--${info.tone}`} />
      <span>{info.label}</span>
      {user.platform && <Text span size="xs" c="dimmed">· {user.platform}</Text>}
    </span>
  )
}

function RoleBadges({ roles, max = 3 }: { roles: Role[], max?: number }) {
  if (roles.length === 0)
    return <Text size="xs" c="dimmed">@everyone</Text>
  const rest = roles.slice(max)
  return (
    <Group gap={4} wrap="nowrap">
      {roles.slice(0, max).map(role => <RoleBadge key={role.id} role={role} />)}
      {rest.length > 0 && (
        <Tooltip label={rest.map(role => role.name).join(', ')}>
          <Badge size="sm" variant="default">+{rest.length}</Badge>
        </Tooltip>
      )}
    </Group>
  )
}

function RoleBadge({ role }: { role: Role }) {
  const color = toHex(role.color)
  return (
    <Badge size="sm" variant="default" className="role-badge"
      leftSection={<span className="role-dot" style={{ background: color ?? 'var(--panel-muted)' }} />}>
      {role.name}
    </Badge>
  )
}

function LastSeen({ user, now }: { user: CoordinatorUser, now: number }) {
  if (isOnline(user))
    return <Text size="xs" c="green" fw={500}>Now</Text>
  return (
    <Tooltip label={formatDateTime(user.lastConnectionAtUtc)}>
      <span className="node-duration">{formatAgo(user.lastConnectionAtUtc, now)}</span>
    </Tooltip>
  )
}

function UserMenu({ coordinatorId, user, onOpen, onSecurity, onDelete }: {
  coordinatorId: string
  user: CoordinatorUser
  onOpen: () => void
  onSecurity: () => void
  onDelete: () => void
}) {
  const navigate = useNavigate()
  return (
    <Menu position="bottom-end" withinPortal>
      <Menu.Target>
        <ActionIcon variant="subtle" color="gray" size="sm" aria-label={`Actions for ${user.username}`}>⋯</ActionIcon>
      </Menu.Target>
      <Menu.Dropdown>
        <Menu.Item leftSection={<PanelIcon name="users" size={14} />} onClick={onOpen}>Details & roles</Menu.Item>
        <Menu.Item leftSection={<PanelIcon name="settings" size={14} />} onClick={onSecurity}>Login & devices</Menu.Item>
        {user.state !== 'System' && (
          <>
            <Menu.Divider />
            <Menu.Item color="red" leftSection={<PanelIcon name="shield" size={14} />}
              onClick={() => { void navigate(banLink(coordinatorId, user)) }}>
              Ban…
            </Menu.Item>
            <Menu.Item color="red" leftSection={<PanelIcon name="trash" size={14} />} onClick={onDelete}>Delete account…</Menu.Item>
          </>
        )}
      </Menu.Dropdown>
    </Menu>
  )
}

const banLink = (coordinatorId: string, user: CoordinatorUser) =>
  `/coordinators/${encodeURIComponent(coordinatorId)}/bans?user=${user.id}`

function UserDetails({ coordinatorId, user, ranked, roleById, owner, color, now, onSecurity, onDelete }: {
  coordinatorId: string
  user: CoordinatorUser
  ranked: Role[]
  roleById: Map<number, Role>
  owner: CoordinatorUser | null
  color?: string
  now: number
  onSecurity: () => void
  onDelete: () => void
}) {
  const setUserRole = useSetUserRole(coordinatorId)
  const region = user.regionName ? `${user.regionName}${user.regionCode ? ` (${user.regionCode})` : ''}` : user.regionCode

  const toggle = (roleId: number, has: boolean) => setUserRole.mutate({ userId: user.id, roleId, has })

  return (
    <Stack gap="lg">
      <div className="user-details-head">
        <UserAvatar user={user} color={color} size={56} />
        <div className="user-names">
          <span className="user-display-name user-display-name--large" style={color ? { color } : undefined}>
            {user.prefix && <span className="user-prefix">{user.prefix}</span>}
            {user.displayName ?? user.username}
          </span>
          <span className="user-handle">@{user.username} · #{user.id}</span>
          <Group gap={4} mt={4}><KindBadges user={user} /></Group>
        </div>
      </div>

      <dl className="user-facts">
        <dt>Status</dt><dd><UserStatus user={user} /></dd>
        <dt>Last seen</dt><dd>{isOnline(user) ? 'Now' : `${formatAgo(user.lastConnectionAtUtc, now)} · ${formatDateTime(user.lastConnectionAtUtc)}`}</dd>
        <dt>First seen</dt><dd>{formatDateTime(user.firstConnectionAtUtc)}</dd>
        <dt>IP</dt><dd>{user.ip ? <span className="mono-text">{user.ip}</span> : '—'}</dd>
        <dt>Region</dt><dd>{region ?? '—'}</dd>
        {isBot(user) && <><dt>Owner</dt><dd>{owner ? `${owner.displayName ?? owner.username} · #${owner.id}` : user.ownerUserId != null ? `#${user.ownerUserId}` : '—'}</dd></>}
      </dl>

      <div>
        <Group justify="space-between" mb={8}>
          <Text fw={600} size="sm">Roles</Text>
          <Text size="xs" c="dimmed">@everyone is always given</Text>
        </Group>
        {setUserRole.error && <Alert color="red" mb="sm" title="The role was not changed">{setUserRole.error.message}</Alert>}
        {ranked.length === 0
          ? <Text size="sm" c="dimmed">No roles yet: make them on the Roles page.</Text>
          : (
            <Stack gap={6}>
              {ranked.map(role => (
                <Checkbox key={role.id} disabled={setUserRole.isPending}
                  checked={user.roleIds.includes(role.id)}
                  onChange={event => toggle(role.id, event.currentTarget.checked)}
                  label={<span className="role-check-label"><span className="role-dot" style={{ background: toHex(roleById.get(role.id)?.color) ?? 'var(--panel-muted)' }} />{role.name}</span>} />
              ))}
            </Stack>
          )}
      </div>

      <Group grow>
        <Button variant="default" leftSection={<PanelIcon name="settings" size={16} />} onClick={onSecurity}>Login & devices</Button>
        {user.state !== 'System' && (
          <Button component={Link} to={banLink(coordinatorId, user)} variant="light" color="red"
            leftSection={<PanelIcon name="shield" size={16} />}>
            Ban…
          </Button>
        )}
      </Group>
      {user.state !== 'System' && (
        <Button variant="light" color="red" leftSection={<PanelIcon name="trash" size={16} />} onClick={onDelete}>
          Delete account…
        </Button>
      )}
    </Stack>
  )
}
