import type { Criticality, Group } from './api/types'
import { api } from './auth/useAuth'

/** The applications each project belongs to, by name: a shared project can be in several. */
export function applicationsByProject(groups: readonly Group[]): Map<string, string[]> {
  const byProject = new Map<string, string[]>()
  for (const group of groups.filter((g) => g.kind === 'application')) {
    for (const project of group.projects) byProject.set(project, [...(byProject.get(project) ?? []), group.name].sort())
  }
  return byProject
}

/** Every group, or none when they can't be read: groups decorate a screen, they never block it. */
export async function loadGroups(): Promise<Group[]> {
  try {
    return (await api.get<Group[]>('/api/v1/groups')) ?? []
  } catch {
    return []
  }
}

/** Groups in tree order: each portfolio followed by what sits in it, with its depth for indenting. */
export function groupTree(groups: readonly Group[]): { group: Group; depth: number }[] {
  const keys = new Set(groups.map((g) => g.key))
  const children = (parent: string | null) =>
    groups
      .filter((g) => (parent === null ? g.parent === null || !keys.has(g.parent) : g.parent === parent))
      .sort((a, b) => (a.kind === b.kind ? a.name.localeCompare(b.name) : a.kind === 'portfolio' ? -1 : 1))
  const out: { group: Group; depth: number }[] = []
  const seen = new Set<string>()
  const walk = (parent: string | null, depth: number) => {
    for (const group of children(parent)) {
      if (seen.has(group.key)) continue
      seen.add(group.key)
      out.push({ group, depth })
      walk(group.key, depth + 1)
    }
  }
  walk(null, 0)
  return out
}

export const criticalities: { value: Criticality; label: string; severity: 'secondary' | 'info' | 'warn' | 'danger' }[] = [
  { value: 'low', label: 'Low', severity: 'secondary' },
  { value: 'medium', label: 'Medium', severity: 'info' },
  { value: 'high', label: 'High', severity: 'warn' },
  { value: 'critical', label: 'Critical', severity: 'danger' },
]

/** One per line or comma, trimmed, without blanks or repeats. */
export function splitList(text: string): string[] {
  return [...new Set(text.split(/[\n,]/).map((v) => v.trim()).filter((v) => v.length > 0))]
}
