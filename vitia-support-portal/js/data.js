/* ---------- Sample data (fake, mock-up only — no backend) ---------- */

const TICKETS = [
 {id:'VT-10482',subj:'Glucose readings not syncing from my meter',cat:'Devices & syncing',st:'In Progress',pri:'High',who:'Maria Alvarez',email:'maria.alvarez@example.com',cid:'C-204518',role:'Patient',upd:'12 min ago',asg:'Dana K.',mine:true,
  msgs:[['Maria Alvarez','Sep 26, 9:14 AM','My meter stopped syncing after the last app update. I re-paired it twice and nothing shows up.','c'],['Dana K. (VITIA Support)','Sep 26, 11:02 AM','Thanks Maria, sorry about that. Which meter model is it, and are you on iOS or Android?','s'],['Maria Alvarez','Sep 27, 8:40 AM','It\'s the AccuRead 200, on Android 14.','c'],['Dana K.','Sep 27, 2:15 PM','Known issue with app 4.2 + AccuRead firmware 1.3. Escalated to mobile team (ENG-2231).','note'],['Dana K. (VITIA Support)','Sep 28, 10:20 AM','We\'ve identified a bug affecting your meter with app 4.2. A fix ships this week — we\'ll update you here.','s']]},
 {id:'VT-10471',subj:'Can\'t add a patient to my provider panel',cat:'Provider portal',st:'Open',pri:'Normal',who:'Dr. Priya Nair',email:'p.nair@clinic.example',cid:'P-88120',role:'Provider',upd:'1 hr ago',asg:'Unassigned',mine:false,
  msgs:[['Dr. Priya Nair','Sep 28, 9:05 AM','Adding a patient by MRN returns "Invalid identifier". Works for other staff in my clinic.','c']]},
 {id:'VT-10466',subj:'Password reset email never arrives',cat:'Account & login',st:'Waiting on Customer',pri:'Normal',who:'Maria Alvarez',email:'maria.alvarez@example.com',cid:'C-204518',role:'Patient',upd:'Yesterday',asg:'Luis M.',mine:true,
  msgs:[['Maria Alvarez','Sep 25, 4:30 PM','I requested a password reset three times and nothing arrives.','c'],['Luis M. (VITIA Support)','Sep 26, 9:00 AM','Could you check spam and confirm the email on your account ends in “…@example.com”?','s']]},
 {id:'VT-10459',subj:'Invoice shows the wrong plan',cat:'Billing & plans',st:'Resolved',pri:'Low',who:'Maria Alvarez',email:'maria.alvarez@example.com',cid:'C-204518',role:'Patient',upd:'Sep 20',asg:'Sam T.',mine:true,
  msgs:[['Maria Alvarez','Sep 18, 1:10 PM','My August invoice lists the Family plan but I\'m on Individual.','c'],['Sam T. (VITIA Support)','Sep 20, 10:45 AM','Corrected. A revised invoice has been emailed. Sorry for the confusion!','s']]},
 {id:'VT-10455',subj:'Export PDF report is blank',cat:'Provider portal',st:'In Progress',pri:'High',who:'Greenway Health Partners',email:'ops@greenway.example',cid:'P-70311',role:'Partner',upd:'3 hr ago',asg:'Dana K.',mine:false,msgs:[['Greenway Health Partners','Sep 27, 3:00 PM','Monthly report exports as a blank PDF for panels over 200 patients.','c']]},
 {id:'VT-10447',subj:'Medication reminder fires at wrong time',cat:'Mobile app',st:'Open',pri:'Normal',who:'James Okafor',email:'j.okafor@example.com',cid:'C-190022',role:'Caregiver',upd:'5 hr ago',asg:'Unassigned',mine:false,msgs:[['James Okafor','Sep 27, 12:00 PM','Reminders come 1 hour late since the daylight saving change.','c']]},
 {id:'VT-10439',subj:'Two-step code not accepted',cat:'Account & login',st:'Waiting on Customer',pri:'High',who:'Elena Petrova',email:'elena.p@example.com',cid:'C-177340',role:'Patient',upd:'Yesterday',asg:'Luis M.',mine:false,msgs:[['Elena Petrova','Sep 26, 6:20 PM','My verification code is rejected every time.','c']]},
 {id:'VT-10431',subj:'How do I share readings with two doctors?',cat:'Privacy & data',st:'Resolved',pri:'Low',who:'Tom Whitfield',email:'tom.w@example.com',cid:'C-160812',role:'Patient',upd:'Sep 24',asg:'Sam T.',mine:false,msgs:[['Tom Whitfield','Sep 23, 8:00 AM','Can two doctors see my data?','c']]}
];

const ARTICLES = [
 ['Pairing your glucose meter with the VITIA app','Devices & syncing','4 min'],['Troubleshooting Bluetooth connection issues','Devices & syncing','5 min'],
 ['I can\'t log in — resetting your password','Account & privacy','2 min'],['Setting up two-step verification','Account & privacy','3 min'],
 ['Sharing your readings with your care team','Account & privacy','3 min'],['Setting medication reminders','Mobile app','3 min'],
 ['Provider portal: adding a new patient','Provider portal','5 min'],['Provider portal: exporting reports','Provider portal','4 min'],['Understanding your plan and invoices','Billing & plans','4 min']
];

/* Status → CSS class / status-chip markup, shared by My Tickets and the Staff console. */
const cls = s => ({'Open':'open','In Progress':'prog','Waiting on Customer':'wait','Resolved':'done'})[s];
const chip = s => `<span class="st ${cls(s)}">${s}</span>`;
