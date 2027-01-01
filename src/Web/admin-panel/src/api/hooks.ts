import { useEffect, useState } from 'react'
import { hashKey, useMutation, useQuery, useQueryClient, type QueryKey } from '@tanstack/react-query'
import {
  assignRole,
  createCoordinator,
  createSfuNode,
  confirmTwoFactor,
  createRole,
  deletePasskey,
  deleteRole,
  disableTwoFactor,
  getCoordinator,
  getCoordinatorUsers,
  getRoles,
  getCoordinatorSettings,
  getCoordinatorSettingsDefaults,
  getWebClient,
  getOverview,
  getSfuNodes,
  getPasskeyOptions,
  getUserSecurity,
  getUserDevices,
  revokeUserDevice,
  deleteUser,
  createLoginCode,
  isConflict,
  offerTwoFactor,
  queryKeys,
  registerPasskey,
  reorderRoles,
  setUserPassword,
  unassignRole,
  updateCoordinatorSettings,
  updateSfuCredentials,
  updateRole,
  type RoleChange,
  type SfuCredentials,
  type UpdateCoordinatorSettings,
  type UpdateRole,
  type UserSecurity,
  addAdministrator,
  changeOwnPassword,
  completeTwoFactorSetupLogin,
  confirmOwnTwoFactor,
  disableOwnTwoFactor,
  endOwnSession,
  getAdministrators,
  getAuthState,
  getOwnSessions,
  getPanelSecurity,
  login,
  logout,
  offerOwnTwoFactor,
  removeAdministrator,
  setPanelSecurity,
  setUpPanel,
  chooseCertificate,
  getAcmeSettings,
  getAcmeTerms,
  getCertificate,
  issueCertificate,
  setAcmeSettings,
  uploadCertificate,
  type CertificateState,
  type ChooseCertificate,
} from './client'
import { createPasskey } from './webauthn'
import { onStatusChange, subscribe, type PanelEvent, type RealtimeStatus } from './realtime'

// The server coalesces signals too; this catches the ones that come right after each other
const refetchDebounceMs = 300

// Every change is signalled, see useLiveUpdates; only the SFU round trips are polled
export const useOverview = () => useQuery({ queryKey: queryKeys.overview, queryFn: getOverview })

export function useCreateCoordinator() {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: createCoordinator,
    onSuccess: () => { void queryClient.invalidateQueries({ queryKey: queryKeys.overview }) },
  })
}

export const useCoordinator = (id: string) =>
  useQuery({ queryKey: queryKeys.coordinator(id), queryFn: () => getCoordinator(id) })

export const useCoordinatorSettings = (id: string) =>
  useQuery({ queryKey: queryKeys.coordinatorSettings(id), queryFn: () => getCoordinatorSettings(id) })

// Fixed in the server build, so fetched once
export const useCoordinatorSettingsDefaults = () =>
  useQuery({ queryKey: queryKeys.coordinatorSettingsDefaults, queryFn: getCoordinatorSettingsDefaults, staleTime: Infinity })

// Fixed for the life of the server: it comes with the image
export const useWebClient = () =>
  useQuery({ queryKey: queryKeys.webClient, queryFn: getWebClient, staleTime: Infinity })

// Connection changes are signalled; the round trip changes on every ping, so it is polled
const sfuNodesPollMs = 5_000

export const useSfuNodes = () =>
  useQuery({ queryKey: queryKeys.sfuNodes, queryFn: getSfuNodes, refetchInterval: sfuNodesPollMs })

export function useCreateSfuNode() {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: createSfuNode,
    onSuccess: () => { void queryClient.invalidateQueries({ queryKey: queryKeys.sfuNodes }) },
  })
}

export function useUpdateSfuCredentials(id: number) {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: (credentials: SfuCredentials) => updateSfuCredentials(id, credentials),
    onSuccess: () => { void queryClient.invalidateQueries({ queryKey: queryKeys.sfuNodes }) },
  })
}

export function useUpdateCoordinatorSettings(id: string) {
  const queryClient = useQueryClient()

  return useMutation({
    mutationFn: (settings: UpdateCoordinatorSettings) => updateCoordinatorSettings(id, settings),
    onSuccess: saved => {
      queryClient.setQueryData(queryKeys.coordinatorSettings(id), saved)
      // The name, the endpoint or the state may have changed
      void queryClient.invalidateQueries({ queryKey: queryKeys.overview })
      // The public address is the domain of the certificate
      void queryClient.invalidateQueries({ queryKey: queryKeys.certificate(id) })
      void queryClient.invalidateQueries({ queryKey: queryKeys.coordinator(id), exact: true })
    },
    onError: error => {
      // Someone else saved first: fetch their settings, the form tells what happened
      if (isConflict(error))
        void queryClient.invalidateQueries({ queryKey: queryKeys.coordinatorSettings(id), exact: true })
    },
  })
}

export const useRoles = (id: string) =>
  useQuery({ queryKey: queryKeys.roles(id), queryFn: () => getRoles(id) })

export const useCoordinatorUsers = (id: string) =>
  useQuery({ queryKey: queryKeys.coordinatorUsers(id), queryFn: () => getCoordinatorUsers(id) })

/** Any role change: the roles and who has them are fetched again, whatever the answer. */
function useRoleMutation<T>(id: string, mutationFn: (variables: T) => Promise<unknown>) {
  const queryClient = useQueryClient()

  return useMutation({
    mutationFn,
    onSettled: () => {
      void queryClient.invalidateQueries({ queryKey: queryKeys.roles(id), exact: true })
      void queryClient.invalidateQueries({ queryKey: queryKeys.coordinatorUsers(id), exact: true })
    },
  })
}

export const useCreateRole = (id: string) => useRoleMutation(id, (role: RoleChange) => createRole(id, role))

export const useUpdateRole = (id: string) =>
  useRoleMutation(id, ({ roleId, role }: { roleId: number, role: UpdateRole }) => updateRole(id, roleId, role))

export const useDeleteRole = (id: string) => useRoleMutation(id, (roleId: number) => deleteRole(id, roleId))

export const useReorderRoles = (id: string) => useRoleMutation(id, (roleIds: number[]) => reorderRoles(id, roleIds))

export const useSetUserRole = (id: string) =>
  useRoleMutation(id, ({ userId, roleId, has }: { userId: number, roleId: number, has: boolean }) =>
    has ? assignRole(id, userId, roleId) : unassignRole(id, userId, roleId))

export const useUserSecurity = (id: string, userId: number) =>
  useQuery({ queryKey: queryKeys.userSecurity(id, userId), queryFn: () => getUserSecurity(id, userId) })

/** A change of what a user logs in with; the answer is the new state, kept as it is. */
function useSecurityMutation<T>(id: string, userId: number, mutationFn: (variables: T) => Promise<UserSecurity>) {
  const queryClient = useQueryClient()

  return useMutation({
    mutationFn,
    onSuccess: security => queryClient.setQueryData(queryKeys.userSecurity(id, userId), security),
  })
}

export const useSetUserPassword = (id: string, userId: number) =>
  useSecurityMutation(id, userId, (password: string | null) => setUserPassword(id, userId, password))

export const useOfferTwoFactor = (id: string, userId: number) =>
  useMutation({ mutationFn: () => offerTwoFactor(id, userId) })

export const useConfirmTwoFactor = (id: string, userId: number) =>
  useSecurityMutation(id, userId, (code: string) => confirmTwoFactor(id, userId, code))

export const useDisableTwoFactor = (id: string, userId: number) =>
  useSecurityMutation(id, userId, () => disableTwoFactor(id, userId))

/** Asks the server for options, lets the browser make the credential, and registers it. */
export const useAddPasskey = (id: string, userId: number) =>
  useSecurityMutation(id, userId, async (label: string | null) => {
    const credential = await createPasskey(await getPasskeyOptions(id, userId))
    return registerPasskey(id, userId, label, credential)
  })

export const useDeletePasskey = (id: string, userId: number) =>
  useSecurityMutation(id, userId, (passkeyId: number) => deletePasskey(id, userId, passkeyId))

export const useUserDevices = (id: string, userId: number) =>
  useQuery({ queryKey: queryKeys.userDevices(id, userId), queryFn: () => getUserDevices(id, userId) })

export const useRevokeUserDevice = (id: string, userId: number) => {
  const queryClient = useQueryClient()

  return useMutation({
    mutationFn: (deviceId: string) => revokeUserDevice(id, userId, deviceId),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: queryKeys.userDevices(id, userId) }),
  })
}

export const useDeleteUser = (id: string) => {
  const queryClient = useQueryClient()

  return useMutation({
    mutationFn: (userId: number) => deleteUser(id, userId),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: queryKeys.coordinatorUsers(id) }),
  })
}

export const useCreateLoginCode = (id: string, userId: number) =>
  useMutation({ mutationFn: () => createLoginCode(id, userId) })

/** What a change signal makes stale; 'all' when the panel may have missed signals. */
function staleQueries(event: PanelEvent): QueryKey[] | 'all' {
  const id = event.coordinatorId
  switch (event.type) {
    case 'connected':
      return 'all'
    case 'coordinatorChanged':
      // The totals and the row of the coordinator on the overview change with it
      // and so do the statuses on the users page
      return id ? [queryKeys.overview, queryKeys.coordinator(id), queryKeys.coordinatorUsers(id)] : [queryKeys.overview]
    case 'coordinatorSettingsChanged':
      // A form being edited keeps its values and tells that the settings changed elsewhere
      return id ? [queryKeys.coordinatorSettings(id)] : []
    case 'coordinatorRolesChanged':
      return id ? [queryKeys.roles(id), queryKeys.coordinatorUsers(id)] : []
    case 'sfuNodesChanged':
      return [queryKeys.sfuNodes]
  }
}

/** Refetches what the server says changed, a short burst of signals at once. Mount once, near the root. */
export function useLiveUpdates() {
  const queryClient = useQueryClient()

  useEffect(() => {
    // By the hash of the key, so the same query is refetched once per burst
    const pending = new Map<string, QueryKey>()
    let refetchAll = false
    let timer: ReturnType<typeof setTimeout> | undefined

    const flush = () => {
      timer = undefined
      if (refetchAll)
        void queryClient.invalidateQueries()
      else
        pending.forEach(queryKey => void queryClient.invalidateQueries({ queryKey, exact: true }))
      pending.clear()
      refetchAll = false
    }

    const unsubscribe = subscribe(event => {
      const stale = staleQueries(event)
      if (stale === 'all')
        refetchAll = true
      else if (stale.length > 0)
        stale.forEach(queryKey => pending.set(hashKey(queryKey), queryKey))
      else
        return
      timer ??= setTimeout(flush, refetchDebounceMs)
    })

    return () => {
      unsubscribe()
      clearTimeout(timer)
    }
  }, [queryClient])
}

export function useRealtimeStatus(): RealtimeStatus {
  const [status, setStatus] = useState<RealtimeStatus>('connecting')
  useEffect(() => onStatusChange(setStatus), [])
  return status
}

/** The current time, updated every second, for live durations. */
export function useNow(): number {
  const [now, setNow] = useState(() => Date.now())
  useEffect(() => {
    const timer = setInterval(() => setNow(Date.now()), 1000)
    return () => clearInterval(timer)
  }, [])
  return now
}

// The panel's own login and administrators

export const useAuthState = () =>
  useQuery({ queryKey: queryKeys.authState, queryFn: getAuthState, staleTime: 0, retry: false })

/** After a login, setup or logout: the gate shows what fits, and nothing of the previous account stays cached. */
function useAuthChanged() {
  const queryClient = useQueryClient()
  return async () => {
    queryClient.removeQueries({ predicate: query => query.queryKey[0] !== queryKeys.authState[0] })
    await queryClient.invalidateQueries({ queryKey: queryKeys.authState })
  }
}

export function useLogin() {
  const changed = useAuthChanged()
  return useMutation({
    mutationFn: ({ username, password, code }: { username: string, password: string, code?: string }) =>
      login(username, password, code),
    onSuccess: async result => { if (result.status === 'SignedIn') await changed() },
  })
}

export function useCompleteTwoFactorSetupLogin() {
  const changed = useAuthChanged()
  return useMutation({
    mutationFn: ({ ticket, code }: { ticket: string, code: string }) => completeTwoFactorSetupLogin(ticket, code),
    onSuccess: async result => { if (result.status === 'SignedIn') await changed() },
  })
}

export function useSetUpPanel() {
  const changed = useAuthChanged()
  return useMutation({
    mutationFn: ({ code, username, password }: { code: string, username: string, password: string }) =>
      setUpPanel(code, username, password),
    onSuccess: changed,
  })
}

export function useLogout() {
  const changed = useAuthChanged()
  return useMutation({ mutationFn: logout, onSettled: changed })
}

export const useChangeOwnPassword = () =>
  useMutation({ mutationFn: ({ current, next }: { current: string, next: string }) => changeOwnPassword(current, next) })

export const useOfferOwnTwoFactor = () => useMutation({ mutationFn: offerOwnTwoFactor })

export function useConfirmOwnTwoFactor() {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: confirmOwnTwoFactor,
    onSuccess: () => { void queryClient.invalidateQueries({ queryKey: queryKeys.authState }) },
  })
}

export function useDisableOwnTwoFactor() {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: disableOwnTwoFactor,
    onSuccess: () => { void queryClient.invalidateQueries({ queryKey: queryKeys.authState }) },
  })
}

export const useOwnSessions = (enabled: boolean) =>
  useQuery({ queryKey: queryKeys.ownSessions, queryFn: getOwnSessions, enabled, staleTime: 0 })

export function useEndOwnSession() {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: endOwnSession,
    onSuccess: () => { void queryClient.invalidateQueries({ queryKey: queryKeys.ownSessions }) },
  })
}

export const useAdministrators = () =>
  useQuery({ queryKey: queryKeys.administrators, queryFn: getAdministrators, staleTime: 0 })

export function useAddAdministrator() {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: ({ username, password }: { username: string, password: string }) => addAdministrator(username, password),
    onSuccess: () => { void queryClient.invalidateQueries({ queryKey: queryKeys.administrators }) },
  })
}

export function useRemoveAdministrator() {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: removeAdministrator,
    onSuccess: () => { void queryClient.invalidateQueries({ queryKey: queryKeys.administrators }) },
  })
}

export const usePanelSecurity = () =>
  useQuery({ queryKey: queryKeys.panelSecurity, queryFn: getPanelSecurity, staleTime: 0 })

export function useSetPanelSecurity() {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: setPanelSecurity,
    onSuccess: security => {
      queryClient.setQueryData(queryKeys.panelSecurity, security)
      void queryClient.invalidateQueries({ queryKey: queryKeys.authState })
    },
  })
}

// Certificates

export const useCertificate = (owner: string) =>
  useQuery({ queryKey: queryKeys.certificate(owner), queryFn: () => getCertificate(owner), staleTime: 0 })

/** Every change answers with the new state; a coordinator's own state may follow the panel's, so all are refetched. */
function useCertificateMutation<T>(owner: string, mutationFn: (value: T) => Promise<CertificateState>) {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn,
    onSuccess: state => {
      queryClient.setQueryData(queryKeys.certificate(owner), state)
      void queryClient.invalidateQueries({ queryKey: ['certificates'] })
    },
    onError: () => { void queryClient.invalidateQueries({ queryKey: queryKeys.certificate(owner) }) },
  })
}

export const useChooseCertificate = (owner: string) =>
  useCertificateMutation(owner, (choice: ChooseCertificate) => chooseCertificate(owner, choice))

export const useUploadCertificate = (owner: string) =>
  useCertificateMutation(owner, (files: { certificate: File, key: File }) =>
    uploadCertificate(owner, files.certificate, files.key))

export const useIssueCertificate = (owner: string) =>
  useCertificateMutation(owner, (_: void) => issueCertificate(owner))

export const useAcmeSettings = () =>
  useQuery({ queryKey: queryKeys.acmeSettings, queryFn: getAcmeSettings, staleTime: 0 })

export function useSetAcmeSettings() {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: setAcmeSettings,
    onSuccess: settings => { queryClient.setQueryData(queryKeys.acmeSettings, settings) },
  })
}

/** Read from Let's Encrypt itself, so kept for the session. */
export const useAcmeTerms = (staging: boolean, enabled: boolean) =>
  useQuery({ queryKey: queryKeys.acmeTerms(staging), queryFn: () => getAcmeTerms(staging), enabled, staleTime: Infinity })
