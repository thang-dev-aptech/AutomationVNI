import { describe, expect, it } from 'vitest'
import * as permissions from '../permissions'
import { ROUTE_ROLES } from '../../../app/router/routeRoles'
import { buildStatCards, DASHBOARD_QUICK_LINKS } from '../../../modules/dashboard/utils/dashboardLayout'

const matrix = {
  Admin: [true, true, true],
  ContentManager: [false, true, true],
  Reviewer: [false, false, true],
}
const allowed = {
  canManageChannels: 0, canViewPlatforms: 1, canCreatePost: 1,
  canEditPost: 1, canDeletePost: 1, canDeleteAllPosts: 1, canSubmitReview: 1,
  canApprovePost: 3, canRejectPost: 3, canSchedulePost: 3, canPublishPost: 3,
  canManageMedia: 1, canManageTemplates: 1, canManageJobs: 0,
  canViewJobs: 2, canViewPosts: 2, canViewMedia: 2, canViewDashboard: 2,
  canViewComments: 2, canManageComments: 2, canViewMessages: 2, canManageMessages: 2,
}

describe('role permissions and routes', () => {
  it.each(Object.keys(matrix))('preserves permissions for %s', (role) => {
    const roles = [role]
    for (const [name, level] of Object.entries(allowed)) {
      const expected = level === 3 ? role !== 'ContentManager' : matrix[role][level]
      expect(permissions[name](roles, 'same', 'same'), name).toBe(expected)
    }
    expect(permissions.hasRole(roles, [role])).toBe(true)
    expect(permissions.hasRole(roles, [])).toBe(true)
    for (const [route, routeRoles] of Object.entries(ROUTE_ROLES)) {
      const expected = ['platforms', 'postsCreate', 'templates'].includes(route) ? matrix[role][1] : matrix[role][2]
      expect(permissions.hasRole(roles, routeRoles), route).toBe(expected)
    }
    expect(buildStatCards({}, roles).some((card) => card.to === '/platforms')).toBe(matrix[role][1])
    const link = DASHBOARD_QUICK_LINKS.find((item) => item.to === '/platforms')
    expect(link.visible({ canViewPlatforms: permissions.canViewPlatforms(roles) })).toBe(matrix[role][1])
  })

  it('preserves ownership checks for editing and deleting', () => {
    for (const name of ['canEditPost', 'canDeletePost']) {
      expect(permissions[name](['Admin'], 'other', 'self')).toBe(true)
      expect(permissions[name](['ContentManager'], 'other', 'self')).toBe(false)
      expect(permissions[name](['ContentManager'], null, 'self')).toBe(true)
      expect(permissions[name](['Reviewer'], 'self', 'self')).toBe(false)
    }
  })
})
