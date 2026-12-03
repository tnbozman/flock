import type { PackageState } from './api/types'

export interface StateLabel {
  label: string
  story: string
  severity: 'success' | 'warn' | 'danger' | 'secondary'
  icon: string
}

/** How each package state reads to a person: plainly first, then in the flock's terms. */
export const packageStates: Record<PackageState, StateLabel> = {
  Approved: { label: 'Approved', story: 'In the flock', severity: 'success', icon: 'pi pi-check-circle' },
  Quarantined: { label: 'Quarantined', story: 'In the sick pen until a vet check clears it', severity: 'warn', icon: 'pi pi-exclamation-triangle' },
  MissingUpstream: { label: 'Missing upstream', story: 'A lost sheep: gone upstream, so it has to leave', severity: 'danger', icon: 'pi pi-question-circle' },
  Rejected: { label: 'Rejected', story: 'Turned away at the gate', severity: 'danger', icon: 'pi pi-ban' },
  Unknown: { label: 'Not approved', story: "A stray: flock has no record of it", severity: 'secondary', icon: 'pi pi-circle' },
}

/** A package URL with a version, such as pkg:npm/left-pad@1.3.0. */
export function looksLikePurl(value: string): boolean {
  return /^pkg:[a-z0-9.+-]+\/.+@.+$/i.test(value.trim())
}
