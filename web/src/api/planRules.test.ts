import { describe, expect, test } from 'vitest';
import { PLAN } from './mock/script.ts';
import { planProblems } from './planRules.ts';
import type { Plan, PlanTask } from './types.ts';

const task = (id: string, files: string[], dependsOn: string[] = []): PlanTask => ({
  id, title: id, description: id, subagent: 'api_backend', files_allowed: files, depends_on: dependsOn, acceptance: ['done'],
});
// A plan has at least one task (minItems: 1 in the schema, a non-empty tuple in the generated type).
const plan = (first: PlanTask, ...rest: PlanTask[]): Plan => ({ summary: 's', risks: [], tasks: [first, ...rest] });

describe('plan rules', () => {
  test("the mock's plan is valid", () => {
    expect(planProblems(PLAN)).toEqual([]);
  });

  test('two tasks that can run in parallel may not write the same file', () => {
    expect(planProblems(plan(task('a', ['src/x.ts']), task('b', ['src/x.ts'])))).toEqual([
      'tasks a and b can run in parallel and both may write src/x.ts',
    ]);
  });

  test('tasks in order may write the same file, directly or through another task', () => {
    expect(planProblems(plan(task('a', ['src/x.ts']), task('b', ['src/x.ts'], ['a'])))).toEqual([]);
    expect(planProblems(plan(task('a', ['src/x.ts']), task('m', ['src/m.ts'], ['a']), task('b', ['src/x.ts'], ['m'])))).toEqual([]);
  });

  test('siblings after a shared task still run in parallel', () => {
    expect(planProblems(plan(task('a', []), task('b', ['f'], ['a']), task('c', ['f'], ['a'])))).toEqual([
      'tasks b and c can run in parallel and both may write f',
    ]);
  });

  test('ids are unique and dependencies exist', () => {
    expect(planProblems(plan(task('a', []), task('a', [])))).toEqual(['task id a is used twice']);
    expect(planProblems(plan(task('a', [], ['nope'])))).toEqual(['task a depends on unknown task nope']);
    expect(planProblems(plan(task('a', [], ['a'])))).toEqual(['task a depends on itself']);
  });

  test('a plan needs at least one task', () => {
    expect(planProblems({ summary: 's', risks: [], tasks: [] as unknown as Plan['tasks'] })).toEqual(['a plan needs at least one task']);
  });

  test('dependency cycles are rejected', () => {
    expect(planProblems(plan(task('a', [], ['b']), task('b', [], ['a'])))[0]).toMatch(/cycle: a -> b -> a/);
  });
});
