import { Alert, Button, Group, Modal, Stack, Text, TextInput } from '@mantine/core'
import { useState } from 'react'
import type { CoordinatorUser } from '../api/client'
import { useDeleteUser } from '../api/hooks'

/** Asks to type the name of the user first: the deletion cannot be undone. */
export function DeleteUserModal({ coordinatorId, user, onClose, onDeleted }: {
  coordinatorId: string
  user: CoordinatorUser
  onClose: () => void
  onDeleted: () => void
}) {
  const remove = useDeleteUser(coordinatorId)
  const [name, setName] = useState('')
  const isConfirmed = name.trim() === user.username

  return (
    <Modal opened onClose={onClose} title={`Delete ${user.username}`} closeOnClickOutside={!remove.isPending}>
      <form onSubmit={event => {
        event.preventDefault()
        if (isConfirmed && !remove.isPending) remove.mutate(user.id, { onSuccess: onDeleted })
      }}>
        <Stack>
          <Text size="sm">
            The account is deleted for good: its name, avatar, devices, ways to log in and roles. It cannot be restored.
          </Text>
          <Text size="sm" c="dimmed">
            The messages stay, shown as from a deleted user.
            {user.kind === 'User' && ' This is not a ban: the same person can make a new account.'}
          </Text>
          <TextInput label={<>Type <b>{user.username}</b> to confirm</>} data-autofocus autoComplete="off"
            value={name} onChange={event => setName(event.currentTarget.value)} />
          {remove.error && <Alert color="red" title="The account was not deleted">{remove.error.message}</Alert>}
          <Group justify="flex-end">
            <Button variant="default" onClick={onClose} disabled={remove.isPending}>Cancel</Button>
            <Button type="submit" color="red" disabled={!isConfirmed} loading={remove.isPending}>Delete account</Button>
          </Group>
        </Stack>
      </form>
    </Modal>
  )
}
