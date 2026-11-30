import {afterEach,beforeEach,describe,expect,it,vi} from 'vitest';
import {cleanup,fireEvent,render,screen,waitFor} from '@testing-library/react';
import {MemoryRouter} from 'react-router-dom';
import {ClassicTicketDetailPanel} from './ClassicTicketDetailPanel';
import type {CachedTicket} from './znunySyncApi';

const mocks=vi.hoisted(()=>({
  readTicketWorkspace:vi.fn(),saveTicketWorkspace:vi.fn(),
  changeZnunyTicketState:vi.fn(),checkZnunyWriteReadiness:vi.fn(),
}));
vi.mock('./znunySyncApi',()=>mocks);
vi.mock('./ZnunyTicketTimerPanel',()=>({ZnunyTicketTimerPanel:()=>null}));
vi.mock('./ZnunyTicketPlanPanel',()=>({ZnunyTicketPlanPanel:()=>null}));
vi.mock('./ZnunyTicketAssignmentPanel',()=>({ZnunyTicketAssignmentPanel:()=>null}));
vi.mock('./ZnunyTicketConversationPanel',()=>({
  ZnunyTicketConversationPanel:({closeRequest}:{closeRequest:number})=>
    <span>Close reply request: {closeRequest}</span>
}));

const ticket:CachedTicket={ticketId:'77',ticketNumber:'20260077',title:'Test',queue:'IT',
  state:'open',stateType:'open',ownerId:1,responsibleId:1,createdAt:null,changedAt:null};
function mount(value=ticket,onChanged=vi.fn()){
  return render(<MemoryRouter><ClassicTicketDetailPanel ticket={value} onChanged={onChanged}/></MemoryRouter>);
}
beforeEach(()=>{
  vi.clearAllMocks();
  mocks.readTicketWorkspace.mockResolvedValue({description:'',ticketUrl:''});
  mocks.changeZnunyTicketState.mockResolvedValue({confirmed:true,cacheUpdated:true});
  vi.spyOn(window,'confirm').mockReturnValue(true);
});
afterEach(()=>{cleanup();vi.restoreAllMocks();});

describe('Ticket completion actions',()=>{
  it('normal Erledigt opens the close reply flow without changing state directly',async()=>{
    mount();
    await waitFor(()=>expect(screen.getByLabelText('Beschreibung')).not.toHaveProperty('disabled',true));
    fireEvent.click(screen.getByRole('button',{name:'Erledigt',exact:true}));
    expect(screen.getByText('Close reply request: 1')).toBeTruthy();
    expect(mocks.changeZnunyTicketState).not.toHaveBeenCalled();
  });
  it('silent completion only requests state change and does not open a reply',async()=>{
    const onChanged=vi.fn();
    mount(ticket,onChanged);
    await waitFor(()=>expect(screen.getByLabelText('Beschreibung')).not.toHaveProperty('disabled',true));
    fireEvent.click(screen.getByRole('button',{name:'Erledigt ohne Benachrichtigung'}));
    await screen.findByText('Ticket in Znuny geschlossen, keine Antwort-E-Mail durch Plenaro versendet.');
    expect(mocks.changeZnunyTicketState).toHaveBeenCalledTimes(1);
    expect(mocks.changeZnunyTicketState).toHaveBeenCalledWith('77',true);
    expect(screen.getByText('Close reply request: 0')).toBeTruthy();
    expect(onChanged).toHaveBeenCalledTimes(1);
  });
  it('cancelled silent completion changes nothing',async()=>{
    vi.mocked(window.confirm).mockReturnValue(false);
    mount();
    await waitFor(()=>expect(screen.getByLabelText('Beschreibung')).not.toHaveProperty('disabled',true));
    fireEvent.click(screen.getByRole('button',{name:'Erledigt ohne Benachrichtigung'}));
    expect(mocks.changeZnunyTicketState).not.toHaveBeenCalled();
  });
  it('does not report success when Znuny has not confirmed',async()=>{
    mocks.changeZnunyTicketState.mockResolvedValue({confirmed:false});
    const onChanged=vi.fn();
    mount(ticket,onChanged);
    fireEvent.click(screen.getByRole('button',{name:'Erledigt ohne Benachrichtigung'}));
    expect((await screen.findByRole('alert')).textContent).toContain('Znuny hat die Statusänderung nicht bestätigt.');
    expect(onChanged).not.toHaveBeenCalled();
  });
  it('closed tickets offer reopening instead of either completion action',async()=>{
    mount({...ticket,state:'closed successful',stateType:'closed'});
    await waitFor(()=>expect(screen.getByLabelText('Beschreibung')).not.toHaveProperty('disabled',true));
    expect(screen.queryByRole('button',{name:'Erledigt',exact:true})).toBeNull();
    expect(screen.queryByRole('button',{name:'Erledigt ohne Benachrichtigung'})).toBeNull();
    fireEvent.click(screen.getByRole('button',{name:'Zurück zu Aktuell'}));
    await waitFor(()=>expect(mocks.changeZnunyTicketState).toHaveBeenCalledWith('77',false));
  });
});
