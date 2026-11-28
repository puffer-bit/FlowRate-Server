import type { components } from './schema'

type Schemas = components['schemas']

export type CreateCoordinator = Schemas['CreateCoordinatorDto']
export type CoordinatorCreated = Schemas['CoordinatorCreatedDto']

export type PanelOverview = Schemas['PanelOverviewDto']
export type CoordinatorSummary = Schemas['CoordinatorSummaryDto']
export type CoordinatorDetails = Schemas['CoordinatorDetailsDto']
export type HybridSession = Schemas['HybridSessionDto']
export type Peer = Schemas['PeerDto']
export type ConnectedUser = Schemas['ConnectedUserDto']
export type CoordinatorState = Schemas['CoordinatorState']
export type CoordinatorSettings = Schemas['CoordinatorSettingsDto']
export type UpdateCoordinatorSettings = Schemas['UpdateCoordinatorSettingsDto']
export type CoordinatorSettingsDefaults = Schemas['CoordinatorSettingsDefaultsDto']
export type RateLimitSettings = Schemas['RateLimitSettingsDto']
export type SfuNode = Schemas['SfuNodeDto']
export type ProxyRoute = NonNullable<Schemas['ProxyRoute']>
export type ProxyService = NonNullable<Schemas['ProxyService']>
export type PushTransport = NonNullable<Schemas['PushTransport']>
export type ProxyCheckRequest = Schemas['ProxyCheckRequestDto']
export type ProxyCheck = Schemas['ProxyCheckDto']
export type SfuCredentials = { username: string, password: string }
export type CreateSfuNode = SfuCredentials & { name: string, host: string, port: number, isSecured: boolean }
export type SfuNodeStatus = Schemas['SfuNodeStatusDto']
export type SfuNodeConnectionState = Schemas['SFUNodeConnectionState']
export type Role = Schemas['RoleDto']
export type RoleChange = Schemas['RoleChangeDto']
export type UpdateRole = Schemas['UpdateRoleDto']
export type Permission = Schemas['Permission']
export type CoordinatorUser = Schemas['CoordinatorUserDto']
export type UserSecurity = Schemas['UserSecurityDto']
export type Passkey = Schemas['PasskeyDto']
export type TwoFactorOffer = Schemas['TwoFactorOfferDto']

export class ApiError extends Error {
  readonly status: number
  /** Validation errors of a 400 answer, by field ("Heartbeat.TimeoutSeconds"; "" for the whole request). */
  readonly errors: Record<string, string[]>

  constructor(status: number, message: string, errors: Record<string, string[]> = {}) {
    super(message)
    this.status = status
    this.errors = errors
  }
}

/** The REST API of the panel; the server keeps the paths in PanelRoutes. */
const apiBase = '/api/panel'

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  const response = await fetch(`${apiBase}${path}`, {
    ...init,
    headers: { Accept: 'application/json', ...(init?.body ? { 'Content-Type': 'application/json' } : {}) },
  })
  if (!response.ok)
    throw await toApiError(response)
  if (response.status === 204)
    return undefined as T
  return (await response.json()) as T
}

async function toApiError(response: Response): Promise<ApiError> {
  const fallback = `${response.status} ${response.statusText}`
  try {
    // ASP.NET Core answers with problem details
    const problem = (await response.json()) as { title?: string, errors?: Record<string, string[]> }
    return new ApiError(response.status, problem.title ?? fallback, problem.errors ?? {})
  } catch {
    return new ApiError(response.status, fallback)
  }
}

/** The server does not know what was asked for: a wrong link, or a coordinator that is not running. */
export const isNotFound = (error: unknown) => error instanceof ApiError && error.status === 404

/** Someone else saved first; nothing was saved. */
export const isConflict = (error: unknown) => error instanceof ApiError && error.status === 409

const get = <T>(path: string) => request<T>(path)
const send = <T>(method: 'POST' | 'PUT' | 'DELETE', path: string, body?: unknown) =>
  request<T>(path, { method, body: body === undefined ? undefined : JSON.stringify(body) })

const coordinatorPath = (id: string) => `/coordinators/${encodeURIComponent(id)}`

export const createCoordinator = (settings: CreateCoordinator) => send<CoordinatorCreated>('POST', '/coordinators', settings)

export const getOverview = () => get<PanelOverview>('/overview')

export const getSfuNodes = () => get<SfuNode[]>('/sfu-nodes')
export const createSfuNode = (node: CreateSfuNode) => send<SfuNode>('POST', '/sfu-nodes', node)
export const updateSfuCredentials = (id: number, credentials: SfuCredentials) =>
  send<SfuNode>('PUT', `/sfu-nodes/${id}/credentials`, credentials)

export const getCoordinator = (id: string) => get<CoordinatorDetails>(coordinatorPath(id))

export const getCoordinatorSettings = (id: string) => get<CoordinatorSettings>(`${coordinatorPath(id)}/settings`)

/** What a new coordinator starts with; sections of the settings form reset to it. */
export const getCoordinatorSettingsDefaults = () => get<CoordinatorSettingsDefaults>('/coordinator-settings/defaults')

export const updateCoordinatorSettings = (id: string, settings: UpdateCoordinatorSettings) =>
  send<CoordinatorSettings>('PUT', `${coordinatorPath(id)}/settings`, settings)

/** Tries one service under the proxy of the form, before it is saved. */
export const checkProxy = (id: string, check: ProxyCheckRequest) =>
  send<ProxyCheck>('POST', `${coordinatorPath(id)}/proxy/check`, check)

/** All roles, lowest first. */
export const getRoles = (id: string) => get<Role[]>(`${coordinatorPath(id)}/roles`)

export const createRole = (id: string, role: RoleChange) => send<Role>('POST', `${coordinatorPath(id)}/roles`, role)

export const updateRole = (id: string, roleId: number, role: UpdateRole) =>
  send<Role>('PUT', `${coordinatorPath(id)}/roles/${roleId}`, role)

export const deleteRole = (id: string, roleId: number) => send<void>('DELETE', `${coordinatorPath(id)}/roles/${roleId}`)

/** Every role but the everyone role, lowest first. */
export const reorderRoles = (id: string, roleIds: number[]) =>
  send<Role[]>('PUT', `${coordinatorPath(id)}/roles/order`, { roleIds })

export const getCoordinatorUsers = (id: string) => get<CoordinatorUser[]>(`${coordinatorPath(id)}/users`)

const userRolePath = (id: string, userId: number, roleId: number) =>
  `${coordinatorPath(id)}/users/${userId}/roles/${roleId}`

/** Answers with the roles the user has now. */
export const assignRole = (id: string, userId: number, roleId: number) =>
  send<number[]>('PUT', userRolePath(id, userId, roleId))

/** Answers with the roles the user has now. */
export const unassignRole = (id: string, userId: number, roleId: number) =>
  send<number[]>('DELETE', userRolePath(id, userId, roleId))

const securityPath = (id: string, userId: number) => `${coordinatorPath(id)}/users/${userId}/security`

/** What the user logs in with: password, one-time codes, passkeys. */
export const getUserSecurity = (id: string, userId: number) => get<UserSecurity>(securityPath(id, userId))

/** Null removes the password. */
export const setUserPassword = (id: string, userId: number, password: string | null) =>
  send<UserSecurity>('PUT', `${securityPath(id, userId)}/password`, { password })

/** A new secret; codes are on once one made from it is confirmed. */
export const offerTwoFactor = (id: string, userId: number) =>
  send<TwoFactorOffer>('POST', `${securityPath(id, userId)}/two-factor`)

export const confirmTwoFactor = (id: string, userId: number, code: string) =>
  send<UserSecurity>('POST', `${securityPath(id, userId)}/two-factor/confirm`, { code })

export const disableTwoFactor = (id: string, userId: number) =>
  send<UserSecurity>('DELETE', `${securityPath(id, userId)}/two-factor`)

/** Options for navigator.credentials.create, binary values in base64url. */
export const getPasskeyOptions = (id: string, userId: number) =>
  send<Record<string, unknown>>('POST', `${securityPath(id, userId)}/passkeys/options`)

export const registerPasskey = (id: string, userId: number, label: string | null, credential: unknown) =>
  send<UserSecurity>('POST', `${securityPath(id, userId)}/passkeys`, { label, credential })

export const deletePasskey = (id: string, userId: number, passkeyId: number) =>
  send<UserSecurity>('DELETE', `${securityPath(id, userId)}/passkeys/${passkeyId}`)

export type UserDevice = Schemas['UserDeviceDto']
export type LoginCode = Schemas['LoginCodeDto']

const userPath = (id: string, userId: number) => `${coordinatorPath(id)}/users/${userId}`

/** The devices of the user's account, the latest used first. */
export const getUserDevices = (id: string, userId: number) => get<UserDevice[]>(`${userPath(id, userId)}/devices`)

/** Removes a device; a connected one is disconnected. */
export const revokeUserDevice = (id: string, userId: number, deviceId: string) =>
  send<void>('DELETE', `${userPath(id, userId)}/devices/${encodeURIComponent(deviceId)}`)

/** A one-time login code, shown once; codes given before stop working. */
export const createLoginCode = (id: string, userId: number) =>
  send<LoginCode>('POST', `${userPath(id, userId)}/login-code`)

// Everything about one coordinator starts with ['coordinator', id]
export const queryKeys = {
  overview: ['overview'] as const,
  coordinator: (id: string) => ['coordinator', id] as const,
  coordinatorSettings: (id: string) => ['coordinator', id, 'settings'] as const,
  sfuNodes: ['sfuNodes'] as const,
  coordinatorSettingsDefaults: ['coordinatorSettingsDefaults'] as const,
  roles: (id: string) => ['coordinator', id, 'roles'] as const,
  coordinatorUsers: (id: string) => ['coordinator', id, 'users'] as const,
  userSecurity: (id: string, userId: number) => ['coordinator', id, 'users', userId, 'security'] as const,
  userDevices: (id: string, userId: number) => ['coordinator', id, 'users', userId, 'devices'] as const,
}

export type GlobalBan = Schemas['BanDTO']
export type CreateGlobalBan = Schemas['CreateBan']
export const getBans = (id: string) => get<GlobalBan[]>(`${coordinatorPath(id)}/bans`)
export const createBan = (id: string, ban: CreateGlobalBan) => send<void>('POST', `${coordinatorPath(id)}/bans`, ban)
export const revokeBan = (id: string, banId: string) => send<void>('DELETE', `${coordinatorPath(id)}/bans/${encodeURIComponent(banId)}`)

/** Why the server goes down; the users are warned with it. */
export type RestartReason = 'Restart' | 'Update' | 'Shutdown'
export type RestartNotice = { reason: RestartReason, at: string, message?: string | null, restartsAtEnd: boolean }
export type AnnounceRestart = { reason: RestartReason, delayMinutes: number, message?: string, restartsAtEnd: boolean }

/** The warning that stands, or null (204) when there is none. */
export const getRestartNotice = async () => (await get<RestartNotice | undefined>('/restart-notice')) ?? null
export const announceRestart = (value: AnnounceRestart) => send<RestartNotice>('POST', '/restart-notice', value)
export const cancelRestartNotice = () => send<void>('DELETE', '/restart-notice')
/** Stops the server at once for its supervisor to start it again; the users get only the going-down notice. */
export const restartNow = (message?: string) => send<void>('POST', '/restart-notice/now', { message })
