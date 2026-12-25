// TypeScript strictness (CG-40) and lint suppressions (CG-14).
export const first: string = ['a'][0]; // expect: TS2322
export const implicit = (value) => String(value); // expect: TS7006
export const nullable = (text: string | null) => text.length; // expect: TS18047
export function loose(value: any) {} // expect: TS6133, @typescript-eslint/no-explicit-any
export async function floating() {
  Promise.resolve(); // expect: @typescript-eslint/no-floating-promises
}

// expect-next: @typescript-eslint/ban-ts-comment
// @ts-ignore
export const ignored: number = 'a';

// expect-next: @eslint-community/eslint-comments/require-description
// eslint-disable-next-line @typescript-eslint/no-explicit-any
export let unexplained: any;

// expect-next: @eslint-community/eslint-comments/no-unlimited-disable
// eslint-disable-next-line -- no rule named
export let unlimited: any;

// expect-next: unused-directive
// eslint-disable-next-line no-debugger -- nothing to suppress here
export const unused = 1;
