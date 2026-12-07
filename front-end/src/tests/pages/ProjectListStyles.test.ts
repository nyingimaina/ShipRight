import fs from 'fs';
import path from 'path';

// A CSS module that does not define a class silently renders an element with no styling: `styles.group` is
// `undefined`, the className is dropped, and the page looks broken with no test failing. This guard compares every
// `styles.x` the page asks for with the classes its own CSS module actually defines.
describe('the projects page styles', () => {
  const read = (relative: string) =>
    fs.readFileSync(path.join(__dirname, '../../', relative), 'utf8');

  it('defines every class the page uses', () => {
    const page = read('pages/projects/index.tsx');
    const css = read('pages/projects/Styles/ProjectList.module.css');

    const used = [...page.matchAll(/styles\.([A-Za-z0-9_]+)/g)].map(m => m[1]);
    const defined = new Set([...css.matchAll(/^\.([A-Za-z0-9_]+)/gm)].map(m => m[1]));

    expect([...new Set(used)].filter(name => !defined.has(name))).toEqual([]);
  });
});
