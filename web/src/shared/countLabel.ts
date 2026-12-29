/** BR-013: counts end at "99+". */
export const isMany = (count: number) => count > 99;
export const countLabel = (count: number) => (isMany(count) ? '99+' : String(count));
