import {afterEach,describe,expect,it,vi} from 'vitest';
import {cleanup,fireEvent,render,screen,waitFor} from '@testing-library/react';
import {AnonymizerPage} from './AnonymizerPage';
afterEach(()=>{cleanup();vi.unstubAllGlobals();vi.restoreAllMocks();});
describe('Anonymizer page',()=>{
  it('loads only global terms, retains mappings across navigation and never sends text',async()=>{
    const fetch=vi.fn(async()=>({ok:true,json:async()=>({terms:['InternalCompany']})}));
    vi.stubGlobal('fetch',fetch);
    const view=render(<AnonymizerPage active knownName="Test Person" knownEmail="test@example.org"/>);
    const input=screen.getByLabelText(/Eingabe – Originaltext/) as HTMLTextAreaElement;
    fireEvent.change(input,{target:{value:'InternalCompany 10.28.11.23'}});
    await waitFor(()=>expect((screen.getByRole('button',{name:'Anonymisieren'}) as HTMLButtonElement).disabled).toBe(false));
    fireEvent.click(screen.getByRole('button',{name:'Anonymisieren'}));
    const masked=(screen.getByLabelText(/Ausgabe –/) as HTMLTextAreaElement).value;
    expect(masked).not.toContain('InternalCompany');expect(masked).not.toContain('10.28.11.23');
    view.rerender(<AnonymizerPage active={false} knownName="Test Person" knownEmail="test@example.org"/>);
    expect(screen.queryByLabelText(/Eingabe – Originaltext/)).toBeNull();
    view.rerender(<AnonymizerPage active knownName="Test Person" knownEmail="test@example.org"/>);
    fireEvent.change(screen.getByLabelText(/Eingabe – Originaltext/),{target:{value:masked}});
    fireEvent.click(screen.getByRole('button',{name:'Wiederherstellen'}));
    expect((screen.getByLabelText(/Ausgabe –/) as HTMLTextAreaElement).value).toBe('InternalCompany 10.28.11.23');
    expect(fetch.mock.calls.length).toBe(2);
    expect(JSON.stringify(fetch.mock.calls)).not.toContain('10.28.11.23');
    expect(JSON.stringify(fetch.mock.calls)).not.toContain(masked);
  });
});

describe('extended category controls',()=>{
  it('shows local counts, warns about disabled secret categories and invalidates stale output',async()=>{
    const fetch=vi.fn(async()=>({ok:true,json:async()=>({terms:[]})}));
    vi.stubGlobal('fetch',fetch);
    render(<AnonymizerPage active knownName="" knownEmail=""/>);
    fireEvent.change(screen.getByLabelText(/Eingabe – Originaltext/),{target:{value:'PASSWORD=secret123! PASSWORD=secret123!'}});
    await waitFor(()=>expect((screen.getByRole('button',{name:'Anonymisieren'}) as HTMLButtonElement).disabled).toBe(false));
    fireEvent.click(screen.getByRole('button',{name:'Anonymisieren'}));
    expect((screen.getByLabelText(/Ausgabe –/) as HTMLTextAreaElement).value).not.toContain('secret123!');
    expect(screen.getByRole('region',{name:'Ersetzungen je Kategorie'}).textContent).toContain('Fundstellen · 2');
    expect((screen.getByLabelText(/Ausgabe –/) as HTMLTextAreaElement).value.match(/PASSWORD=/g)).toHaveLength(2);
    fireEvent.click(screen.getByRole('checkbox',{name:/Passwörter/}));
    expect((screen.getByLabelText(/Ausgabe –/) as HTMLTextAreaElement).value).toBe('');
    expect(screen.getByRole('alert').textContent).toContain('deaktiviert');
    expect(fetch.mock.calls).toHaveLength(1);
    expect(JSON.stringify(fetch.mock.calls)).not.toContain('secret123!');
  });
});
